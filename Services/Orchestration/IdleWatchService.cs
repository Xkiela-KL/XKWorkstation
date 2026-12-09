using System.Text.Json;
using XKWorkstation.Models;
using XKWorkstation.Models.Orchestration;

namespace XKWorkstation.Services.Orchestration {
	public sealed class IdleWatchState {
		public bool Armed { get; set; }
		public PowerAction Action { get; set; } = PowerAction.Sleep;
		public int GraceMinutes { get; set; } = 5;
		public string? ArmedBy { get; set; }
		public DateTimeOffset? ArmedAt { get; set; }
		/// <summary>Frühestens ab hier zählen (z. B. Mindestlaufzeit nach einem geplanten Start).</summary>
		public DateTimeOffset? NotBefore { get; set; }
		/// <summary>
		/// Ist der Orchestrator dauerhaft nicht erreichbar (nach einem Kaltstart ohne Anmeldung läuft er nicht),
		/// darf die Aktion trotzdem versucht werden – die Sicherheitsprüfung lässt sie nur durch, wenn niemand
		/// angemeldet ist und damit keine Agentenarbeit laufen kann.
		/// </summary>
		public bool AllowWithoutOrchestrator { get; set; }
	}

	public sealed record IdleBusyItem(string Project, string What);

	public enum IdleStatus { Off, Unknown, Busy, Counting, Firing, Blocked, Holding }

	/// <summary>
	/// Leerlauf-Automatik (global über alle Projekte): sobald kein Agent mehr arbeitet und keine Jobs laufen –
	/// alle warten nur noch auf den Benutzer –, wird nach einer stabilen Wartezeit einmalig eine Energieaktion
	/// ausgeführt. Die Sicherheitsprüfung des Orchestrators (ungespeicherte Pakete, Sperren) gilt zusätzlich.
	/// </summary>
	public sealed class IdleWatchService : BackgroundService {
		private static readonly TimeSpan Tick = TimeSpan.FromSeconds(10);
		private static readonly TimeSpan UnknownFallbackAfter = TimeSpan.FromMinutes(10);
		private static readonly TimeSpan UnknownRetryInterval = TimeSpan.FromMinutes(10);

		private readonly OrchestratorProjection _projection;
		private readonly PowerControlService _power;
		private readonly WorkstationState _workstation;
		private readonly ActionLogService _log;
		private readonly string _file;
		private readonly object _lock = new();
		private IdleWatchState _state;

		public DateTimeOffset? IdleSince { get; private set; }
		public DateTimeOffset? UnknownSince { get; private set; }
		private DateTimeOffset? _unknownRetryAfter;
		public IdleStatus Status { get; private set; } = IdleStatus.Off;
		public IReadOnlyList<IdleBusyItem> Busy { get; private set; } = [];
		public string? LastMessage { get; private set; }

		public event Action? Changed;

		public IdleWatchService(OrchestratorProjection projection, PowerControlService power, WorkstationState workstation,
			ActionLogService log, IHostEnvironment env) {
			_projection = projection;
			_power = power;
			_workstation = workstation;
			_log = log;
			_file = Path.Combine(env.ContentRootPath, "data", "idlewatch.json");
			_state = Load(_file);
			if (_state.Armed)
				Status = IdleStatus.Unknown;
		}

		public IdleWatchState Current {
			get {
				lock (_lock)
					return new IdleWatchState {
						Armed = _state.Armed, Action = _state.Action, GraceMinutes = _state.GraceMinutes, ArmedBy = _state.ArmedBy, ArmedAt = _state.ArmedAt,
						NotBefore = _state.NotBefore, AllowWithoutOrchestrator = _state.AllowWithoutOrchestrator
					};
			}
		}

		public DateTimeOffset? FiresAt => _state.Armed && IdleSince is { } s ? s + TimeSpan.FromMinutes(_state.GraceMinutes) : null;

		public void Arm(PowerAction action, int graceMinutes, string by, DateTimeOffset? notBefore = null, bool allowWithoutOrchestrator = false) {
			if (action is not (PowerAction.Sleep or PowerAction.Hibernate or PowerAction.Shutdown))
				throw new ArgumentOutOfRangeException(nameof(action));
			lock (_lock) {
				_state = new IdleWatchState {
					Armed = true, Action = action, GraceMinutes = Math.Clamp(graceMinutes, 0, 120), ArmedBy = by, ArmedAt = DateTimeOffset.UtcNow,
					NotBefore = notBefore, AllowWithoutOrchestrator = allowWithoutOrchestrator
				};
				IdleSince = null;
				UnknownSince = null;
				_unknownRetryAfter = null;
				Status = IdleStatus.Unknown;
				Save();
			}
			_log.Add("Leerlauf-Automatik scharf", $"{PowerControlService.DisplayName(action)}, sobald alle Agents warten (+{_state.GraceMinutes} Min) – {by}");
			Evaluate(DateTimeOffset.UtcNow);
			Changed?.Invoke();
		}

		public void Disarm(string by, string? reason = null) {
			lock (_lock) {
				if (!_state.Armed)
					return;
				_state.Armed = false;
				IdleSince = null;
				UnknownSince = null;
				Status = IdleStatus.Off;
				Save();
			}
			_log.Add("Leerlauf-Automatik aus", reason ?? $"abgeschaltet von {by}", isSystem: reason is not null);
			Changed?.Invoke();
		}

		/// <summary>Was die Automatik noch aufhält (global über alle Projekte). Null = unbekannt.</summary>
		public static IReadOnlyList<IdleBusyItem>? FindBusy(HostSnapshot? snapshot) {
			if (snapshot is null)
				return null;
			var busy = new List<IdleBusyItem>();
			foreach (var p in snapshot.Projects) {
				foreach (var a in p.Agents.Where(a => a.State is "Working" or "Silent" && a.WaitKind != "Permission"))
					busy.Add(new IdleBusyItem(p.Name, $"{a.Topic ?? a.Name} {(a.State == "Silent" ? "(still – evtl. noch am Rechnen)" : "arbeitet")}"));
				foreach (var j in p.Jobs.Where(j => j.IsActive && j.State is not ("AwaitingApproval" or "Blocked" or "OutcomeUnknown" or "Reconciling")))
					busy.Add(new IdleBusyItem(p.Name, $"Job {j.Type} ({j.State})"));
			}
			return busy;
		}

		protected override async Task ExecuteAsync(CancellationToken ct) {
			while (!ct.IsCancellationRequested) {
				try {
					await EvaluateAndFireAsync(DateTimeOffset.UtcNow);
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					LastMessage = ex.Message;
				}
				await Task.Delay(Tick, ct);
			}
		}

		/// <summary>Bewertet den Zustand; feuert, wenn der Leerlauf lange genug stabil ist.</summary>
		public async Task EvaluateAndFireAsync(DateTimeOffset now) {
			var fire = Evaluate(now);
			var fallback = !fire && ShouldTryWithoutOrchestrator(now);
			if (!fire && !fallback)
				return;
			var action = _state.Action;
			Status = IdleStatus.Firing;
			Changed?.Invoke();
			if (fallback) {
				_unknownRetryAfter = now + UnknownRetryInterval;
				_log.Add("Leerlauf-Automatik versucht es ohne Orchestrator", $"Seit {(int)(now - UnknownSince!.Value).TotalMinutes} Min kein Orchestrator – {PowerControlService.DisplayName(action)}, falls niemand angemeldet ist", isSystem: true);
			} else {
				_log.Add("Leerlauf-Automatik löst aus", $"Alle Agents warten seit {_state.GraceMinutes} Min – {PowerControlService.DisplayName(action)}", isSystem: true);
			}
			var (outcome, message) = await _power.ExecuteAsync(action, "Leerlauf-Automatik");
			if (outcome == ActionOutcome.Blocked) {
				// Sicherheitsprüfung meldet noch etwas (z. B. ungespeicherte Pakete): weiter beobachten, nicht erzwingen.
				lock (_lock) {
					IdleSince = null;
					Status = fallback ? IdleStatus.Unknown : IdleStatus.Blocked;
					LastMessage = message;
				}
			} else {
				LastMessage = message;
				Disarm("system", $"ausgelöst: {PowerControlService.DisplayName(action)} ({outcome})");
			}
			Changed?.Invoke();
		}

		/// <summary>Orchestrator dauerhaft weg, aber laut Einstellung trotzdem versuchen (Sicherheitsprüfung entscheidet).</summary>
		public bool ShouldTryWithoutOrchestrator(DateTimeOffset now) {
			lock (_lock) {
				return _state.Armed && _state.AllowWithoutOrchestrator && Status == IdleStatus.Unknown
					&& UnknownSince is { } since && now - since >= UnknownFallbackAfter
					&& (_unknownRetryAfter is not { } retry || now >= retry);
			}
		}

		/// <summary>Aktualisiert Status/Leerlaufbeginn. True, wenn jetzt ausgelöst werden soll.</summary>
		public bool Evaluate(DateTimeOffset now) {
			lock (_lock) {
				if (!_state.Armed) {
					Status = IdleStatus.Off;
					return false;
				}
				if (_workstation.IsOnline == false) {
					// PC ist schon aus/schläft: nichts mehr zu tun.
					_state.Armed = false;
					Save();
					Status = IdleStatus.Off;
					IdleSince = null;
					_log.Add("Leerlauf-Automatik aus", "Workstation ist bereits offline", isSystem: true);
					Changed?.Invoke();
					return false;
				}
				var busy = _projection.IsConnected ? FindBusy(_projection.Latest) : null;
				var before = (Status, IdleSince);
				if (_state.NotBefore is { } notBefore && now < notBefore) {
					Status = IdleStatus.Holding;
					IdleSince = null;
					UnknownSince = null;
					Busy = busy ?? [];
				} else if (busy is null) {
					Status = IdleStatus.Unknown;
					IdleSince = null;
					UnknownSince ??= now;
					Busy = [];
				} else if (busy.Count > 0) {
					UnknownSince = null;
					Status = IdleStatus.Busy;
					IdleSince = null;
					Busy = busy;
				} else {
					Busy = [];
					UnknownSince = null;
					IdleSince ??= now;
					Status = IdleStatus.Counting;
				}
				if (before != (Status, IdleSince))
					Changed?.Invoke();
				return Status == IdleStatus.Counting && now - IdleSince >= TimeSpan.FromMinutes(_state.GraceMinutes);
			}
		}

		private void Save() {
			Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
			AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(_state));
		}

		private static IdleWatchState Load(string file) {
			try {
				return File.Exists(file) ? JsonSerializer.Deserialize<IdleWatchState>(File.ReadAllText(file)) ?? new() : new();
			} catch (JsonException) {
				return new();
			}
		}
	}
}
