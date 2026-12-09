using System.Text.Json;
using System.Text.Json.Serialization;
using XKWorkstation.Models;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Services {
	[JsonConverter(typeof(JsonStringEnumConverter))]
	public enum ScheduledWakeState { Pending, Waking, Done, Failed, Missed, Cancelled }

	public sealed class ScheduledWake {
		public Guid Id { get; set; } = Guid.NewGuid();
		public DateTimeOffset At { get; set; }
		/// <summary>Was danach passiert, sobald alle Agents fertig sind. Null = Workstation bleibt an.</summary>
		public PowerAction? Then { get; set; }
		public int GraceMinutes { get; set; } = 5;
		/// <summary>So lange nach dem Start wird auf keinen Fall abgeschaltet (Zeit, um Arbeit aufzunehmen).</summary>
		public int MinUptimeMinutes { get; set; } = 15;
		public string CreatedBy { get; set; } = "";
		public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

		public ScheduledWakeState State { get; set; } = ScheduledWakeState.Pending;
		public DateTimeOffset? StartedAt { get; set; }
		public DateTimeOffset? LastPacketAt { get; set; }
		public int Packets { get; set; }
		public DateTimeOffset? FinishedAt { get; set; }
		public string? Message { get; set; }

		public bool IsOpen => State is ScheduledWakeState.Pending or ScheduledWakeState.Waking;
	}

	/// <summary>
	/// Geplanter Start: weckt die Workstation zu einem festen Zeitpunkt per Wake-on-LAN (vom Pi aus, funktioniert
	/// auch aus Ruhemodus/Ruhezustand/ausgeschaltet – sofern BIOS und Netzwerkkarte es erlauben) und schaltet danach
	/// optional die Leerlauf-Automatik scharf, damit der PC wieder ausgeht, sobald alle Agents fertig sind.
	/// </summary>
	public sealed class WakeScheduleService : BackgroundService {
		private static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);
		/// <summary>War der Pi zur geplanten Zeit selbst aus, wird ein Start nur bis so lange danach nachgeholt.</summary>
		public static readonly TimeSpan CatchUpWindow = TimeSpan.FromMinutes(30);
		public static readonly TimeSpan PacketInterval = TimeSpan.FromMinutes(2);
		public static readonly TimeSpan WakeTimeout = TimeSpan.FromMinutes(10);
		private static readonly TimeSpan KeepHistory = TimeSpan.FromDays(7);

		private readonly PowerControlService _power;
		private readonly WorkstationState _workstation;
		private readonly IdleWatchService _idle;
		private readonly ActionLogService _log;
		private readonly string _file;
		private readonly object _lock = new();
		private readonly SemaphoreSlim _run = new(1, 1);
		private List<ScheduledWake> _items;

		public event Action? Changed;

		public WakeScheduleService(PowerControlService power, WorkstationState workstation, IdleWatchService idle,
			ActionLogService log, IHostEnvironment env) {
			_power = power;
			_workstation = workstation;
			_idle = idle;
			_log = log;
			_file = Path.Combine(env.ContentRootPath, "data", "wakeschedule.json");
			_items = Load(_file);
		}

		public IReadOnlyList<ScheduledWake> Items {
			get {
				lock (_lock)
					return _items.Where(i => i.IsOpen).OrderBy(i => i.At)
						.Concat(_items.Where(i => !i.IsOpen).OrderByDescending(i => i.FinishedAt ?? i.At))
						.Select(Clone).ToList();
			}
		}

		public ScheduledWake Add(DateTimeOffset at, PowerAction? then, int graceMinutes, int minUptimeMinutes, string by, DateTimeOffset now) {
			if (then is not (null or PowerAction.Sleep or PowerAction.Hibernate or PowerAction.Shutdown))
				throw new ArgumentOutOfRangeException(nameof(then));
			if (at <= now)
				throw new ArgumentException("Der Zeitpunkt liegt in der Vergangenheit.", nameof(at));
			if (at > now.AddDays(30))
				throw new ArgumentException("Höchstens 30 Tage im Voraus.", nameof(at));
			var item = new ScheduledWake {
				At = at, Then = then, GraceMinutes = Math.Clamp(graceMinutes, 0, 120), MinUptimeMinutes = Math.Clamp(minUptimeMinutes, 0, 240),
				CreatedBy = by, CreatedAt = now
			};
			lock (_lock) {
				_items.Add(item);
				Save();
			}
			_log.Add("Start geplant", $"{at.ToLocalTime():dd.MM. HH:mm} Uhr – danach {Describe(item)} ({by})");
			Changed?.Invoke();
			return Clone(item);
		}

		public bool Cancel(Guid id, string by) {
			ScheduledWake? item;
			lock (_lock) {
				item = _items.FirstOrDefault(i => i.Id == id && i.IsOpen);
				if (item is null)
					return false;
				item.State = ScheduledWakeState.Cancelled;
				item.FinishedAt = DateTimeOffset.UtcNow;
				item.Message = $"abgebrochen von {by}";
				Save();
			}
			_log.Add("Geplanter Start abgebrochen", $"{item.At.ToLocalTime():dd.MM. HH:mm} Uhr ({by})");
			Changed?.Invoke();
			return true;
		}

		public static string Describe(ScheduledWake w) => w.Then is { } a
			? $"{PowerControlService.DisplayName(a)}, sobald alle Agents fertig sind (frühestens nach {w.MinUptimeMinutes} Min)"
			: "bleibt an";

		protected override async Task ExecuteAsync(CancellationToken ct) {
			while (!ct.IsCancellationRequested) {
				try {
					await ProcessAsync(DateTimeOffset.UtcNow);
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					_log.Add("Geplanter Start", ex.Message, success: false, isSystem: true);
				}
				await Task.Delay(Tick, ct);
			}
		}

		/// <summary>Ein Durchlauf: fällige Starts auslösen, wartende Starts verfolgen.</summary>
		public async Task ProcessAsync(DateTimeOffset now) {
			if (!await _run.WaitAsync(0))
				return;
			try {
				List<ScheduledWake> work;
				lock (_lock) {
					work = _items.Where(i => i.State == ScheduledWakeState.Waking || i.State == ScheduledWakeState.Pending && i.At <= now).ToList();
				}
				foreach (var item in work)
					await StepAsync(item, now);
				Prune(now);
			} finally {
				_run.Release();
			}
		}

		private async Task StepAsync(ScheduledWake item, DateTimeOffset now) {
			if (item.State == ScheduledWakeState.Pending) {
				if (now - item.At > CatchUpWindow) {
					Finish(item, ScheduledWakeState.Missed, "Zum geplanten Zeitpunkt lief das Dashboard nicht – nicht nachgeholt.", now);
					_log.Add("Geplanter Start verpasst", $"{item.At.ToLocalTime():dd.MM. HH:mm} Uhr", success: false, isSystem: true);
					return;
				}
				lock (_lock) {
					item.State = ScheduledWakeState.Waking;
					item.StartedAt = now;
					Save();
				}
				_log.Add("Geplanter Start", $"{item.At.ToLocalTime():HH:mm} Uhr – {Describe(item)}", isSystem: true);
				Changed?.Invoke();
			}

			if (_workstation.IsOnline == true) {
				AfterWake(item, now);
				return;
			}

			if (now - item.StartedAt >= WakeTimeout) {
				Finish(item, ScheduledWakeState.Failed, $"Workstation nach {(int)WakeTimeout.TotalMinutes} Min nicht erreichbar – Wake-on-LAN im BIOS/an der Netzwerkkarte aktiv?", now);
				_log.Add("Geplanter Start fehlgeschlagen", "Workstation wurde nicht erreichbar", success: false, isSystem: true);
				return;
			}

			if (item.LastPacketAt is null || now - item.LastPacketAt >= PacketInterval) {
				var (outcome, message) = await _power.ExecuteAsync(PowerAction.Wake, "Geplanter Start");
				lock (_lock) {
					item.LastPacketAt = now;
					item.Packets++;
					item.Message = outcome == ActionOutcome.Success ? $"Magic Packet gesendet ({item.Packets}×) – warte auf die Workstation …" : message;
					Save();
				}
				Changed?.Invoke();
			}
		}

		private void AfterWake(ScheduledWake item, DateTimeOffset now) {
			string message;
			if (item.Then is { } action) {
				var notBefore = now + TimeSpan.FromMinutes(item.MinUptimeMinutes);
				_idle.Arm(action, item.GraceMinutes, $"Geplanter Start ({item.CreatedBy})", notBefore, allowWithoutOrchestrator: true);
				message = $"Workstation läuft – {Describe(item)}.";
			} else {
				message = "Workstation läuft.";
			}
			Finish(item, ScheduledWakeState.Done, item.Packets == 0 ? "War bereits an. " + message : message, now);
		}

		private void Finish(ScheduledWake item, ScheduledWakeState state, string message, DateTimeOffset now) {
			lock (_lock) {
				item.State = state;
				item.FinishedAt = now;
				item.Message = message;
				Save();
			}
			Changed?.Invoke();
		}

		private void Prune(DateTimeOffset now) {
			lock (_lock) {
				if (_items.RemoveAll(i => !i.IsOpen && now - (i.FinishedAt ?? i.At) > KeepHistory) > 0)
					Save();
			}
		}

		private static ScheduledWake Clone(ScheduledWake w) => new() {
			Id = w.Id, At = w.At, Then = w.Then, GraceMinutes = w.GraceMinutes, MinUptimeMinutes = w.MinUptimeMinutes, CreatedBy = w.CreatedBy,
			CreatedAt = w.CreatedAt, State = w.State, StartedAt = w.StartedAt, LastPacketAt = w.LastPacketAt, Packets = w.Packets,
			FinishedAt = w.FinishedAt, Message = w.Message
		};

		private void Save() {
			Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
			AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(_items));
		}

		private static List<ScheduledWake> Load(string file) {
			try {
				return File.Exists(file) ? JsonSerializer.Deserialize<List<ScheduledWake>>(File.ReadAllText(file)) ?? [] : [];
			} catch (JsonException) {
				return [];
			}
		}
	}
}
