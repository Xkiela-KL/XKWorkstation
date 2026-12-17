using System.Text;
using System.Text.Json;
using XKStandby.Core;
using XKWorkstation.Services.Push;

namespace XKWorkstation.Services.Standby {
	/// <summary>
	/// Verbindung zum Standby-Agent XKStandby auf der Workstation (tools/XKStandby). Der Agent entscheidet selbst
	/// (auch wenn der Pi weg ist); die Website liest per SSH seinen Status, schreibt die Einstellungen und
	/// leitet "Abbrechen" weiter. Beginnt eine Vorwarnung, geht eine Push-Benachrichtigung an alle angemeldeten Geräte.
	/// </summary>
	public sealed class StandbyService : BackgroundService {
		public const string Dir = @"C:\ProgramData\XKStandby";
		private static readonly TimeSpan Poll = TimeSpan.FromSeconds(10);
		/// <summary>Älter als das: der Agent läuft nicht (oder der PC schläft).</summary>
		public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);

		private static readonly HashSet<string> Mirrored = new(StringComparer.Ordinal) {
			"Vorwarnung", "Vorwarnung abgebrochen", "Standby ausgelöst", "Ruhezustand ausgelöst", "Standby fehlgeschlagen",
			"Testmodus: jetzt wäre Standby ausgelöst worden", "XKStandby beendet"
		};

		private readonly RemoteCommandService _remote;
		private readonly WorkstationState _workstation;
		private readonly ActionLogService _log;
		private readonly WebPushService _push;
		private readonly ILogger<StandbyService> _logger;
		private readonly string _file;
		private readonly object _lock = new();
		private readonly SemaphoreSlim _wake = new(0);
		private StandbySettings _desired;
		private DateTimeOffset? _lastMirrored;
		private DateTimeOffset? _pushedWarning;

		public StandbyStatus? Latest { get; private set; }
		public DateTimeOffset? LastRead { get; private set; }
		public string? LastError { get; private set; }
		public event Action? Changed;

		public StandbyService(RemoteCommandService remote, WorkstationState workstation, ActionLogService log, WebPushService push,
			IHostEnvironment env, ILogger<StandbyService> logger) {
			_remote = remote;
			_workstation = workstation;
			_log = log;
			_push = push;
			_logger = logger;
			_file = Path.Combine(env.ContentRootPath, "data", "standby.json");
			_desired = Load(_file);
		}

		public StandbySettings Desired {
			get { lock (_lock) return _desired; }
		}

		/// <summary>Läuft der Agent gerade (frischer Status)?</summary>
		public bool AgentAlive => Latest is { } s && DateTimeOffset.UtcNow - s.UpdatedUtc < StaleAfter;

		/// <summary>Stimmen die Einstellungen auf dem PC mit denen der Website überein?</summary>
		public bool InSync => Latest is { } s && Same(s.Settings, Desired);

		public async Task<string?> SaveAsync(StandbySettings settings, string by) {
			settings = StandbySettings.Clamp(settings);
			lock (_lock) {
				_desired = settings;
				Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
				AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(settings, StandbyJson.Options));
			}
			_log.Add("Standby-Automatik geändert", $"{Summary(settings)} – {by}");
			var error = await PushSettingsAsync(settings);
			_wake.Release();
			Changed?.Invoke();
			return error;
		}

		public async Task<string?> CancelAsync(string by) {
			var line = $"{DateTimeOffset.UtcNow:O}|{by}";
			var result = await WriteRemoteFileAsync("cancel", line);
			_log.Add("Standby abgebrochen", by, success: result is null);
			_wake.Release();
			return result;
		}

		public static string Summary(StandbySettings s) => !s.Enabled ? "aus"
			: $"{(s.TestMode ? "Testmodus, " : "")}{(s.Action == "hibernate" ? "Ruhezustand" : "Standby")} nach {s.IdleMinutes} Min ohne Eingabe und Arbeit (Vorwarnung in den letzten {s.WarningSeconds} s)"
			  + (s.KeepAwakeUntil is { } k && k > DateTimeOffset.UtcNow ? $", wach bis {k.ToLocalTime():dd.MM. HH:mm}" : "");

		protected override async Task ExecuteAsync(CancellationToken ct) {
			while (!ct.IsCancellationRequested) {
				try {
					if (_workstation.IsOnline == true)
						await RefreshAsync();
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					LastError = ex.Message;
				}
				try {
					await _wake.WaitAsync(Poll, ct);
				} catch (OperationCanceledException) {
					return;
				}
			}
		}

		public async Task RefreshAsync() {
			var result = await _remote.RunAsync($"type \"{Dir}\\status.json\"", 10);
			if (!result.Success) {
				LastError = result.StdErr.Contains("cannot find", StringComparison.OrdinalIgnoreCase) || result.StdErr.Contains("nicht finden", StringComparison.OrdinalIgnoreCase)
					? "XKStandby ist auf der Workstation nicht installiert."
					: $"Status nicht lesbar: {(string.IsNullOrWhiteSpace(result.StdErr) ? $"Exit-Code {result.ExitCode}" : result.StdErr)}";
				Changed?.Invoke();
				return;
			}
			var status = JsonSerializer.Deserialize<StandbyStatus>(result.StdOut, StandbyJson.Options)!;
			Apply(status, DateTimeOffset.UtcNow);
			// Nach einem Neustart oder wenn der PC aus war: Einstellungen der Website nachtragen.
			if (DateTimeOffset.UtcNow - status.UpdatedUtc < StaleAfter && !Same(status.Settings, Desired))
				await PushSettingsAsync(Desired);
		}

		/// <summary>Neuen Status übernehmen: Protokoll spiegeln, bei neuer Vorwarnung Push senden.</summary>
		public void Apply(StandbyStatus status, DateTimeOffset now) {
			Latest = status;
			LastRead = now;
			LastError = null;

			var fresh = status.Log.Where(l => Mirrored.Contains(l.Title) && (_lastMirrored is null || l.At > _lastMirrored)).OrderBy(l => l.At).ToList();
			// Beim ersten Lesen nach dem Start der Website nichts Altes nachtragen.
			if (_lastMirrored is not null)
				foreach (var l in fresh)
					_log.Add($"Standby: {l.Title}", l.Detail, success: l.Title != "Standby fehlgeschlagen", isSystem: true);
			_lastMirrored = status.Log.Count > 0 ? status.Log.Max(l => l.At) : _lastMirrored ?? now;

			if (status.Phase == StandbyPhase.Warning && status.WarningUntil is { } until && until > now && _pushedWarning != until) {
				_pushedWarning = until;
				var seconds = (int)Math.Ceiling((until - now).TotalSeconds);
				var what = status.Settings.Action == "hibernate" ? "den Ruhezustand" : "Standby";
				var quiet = status.CalmSince is { } calm ? Math.Max(1, (int)Math.Round((now - calm).TotalMinutes)) : status.Settings.IdleMinutes;
				_ = _push.SendToAllAsync(new PushMessage(
					$"Workstation geht in {seconds} s in {what}",
					$"Seit {quiet} Min keine Eingabe und keine Arbeit. Tippe auf „Abbrechen“, damit sie an bleibt.",
					Tag: "xk-standby", Url: "/", RequireInteraction: true, ExpiresAt: until,
					Actions: [new PushAction("cancel-standby", "Abbrechen", Post: "/api/standby/cancel")]), ttlSeconds: Math.Max(10, seconds));
			}
			Changed?.Invoke();
		}

		private async Task<string?> PushSettingsAsync(StandbySettings settings) {
			if (_workstation.IsOnline != true)
				return "Workstation ist offline – die Einstellungen werden übertragen, sobald sie wieder läuft.";
			return await WriteRemoteFileAsync("settings.json", JsonSerializer.Serialize(settings, StandbyJson.Options));
		}

		/// <summary>Schreibt eine Datei nach C:\ProgramData\XKStandby (Inhalt base64-kodiert, kein Quoting-Risiko).</summary>
		private async Task<string?> WriteRemoteFileAsync(string name, string content) {
			var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(content));
			var command = $"powershell -NoProfile -NonInteractive -Command \"New-Item -ItemType Directory -Force '{Dir}' | Out-Null; "
				+ $"[IO.File]::WriteAllBytes('{Dir}\\{name}.tmp', [Convert]::FromBase64String('{b64}')); "
				+ $"Move-Item -Force '{Dir}\\{name}.tmp' '{Dir}\\{name}'\"";
			var result = await _remote.RunAsync(command, 20);
			if (result.Success)
				return null;
			var error = string.IsNullOrWhiteSpace(result.StdErr) ? $"Exit-Code {result.ExitCode}" : result.StdErr;
			_logger.LogWarning("XKStandby: {Name} nicht geschrieben: {Error}", name, error);
			return $"Übertragung an die Workstation fehlgeschlagen: {error}";
		}

		public static bool Same(StandbySettings a, StandbySettings b) =>
			JsonSerializer.Serialize(StandbySettings.Clamp(a), StandbyJson.Options) == JsonSerializer.Serialize(StandbySettings.Clamp(b), StandbyJson.Options);

		public static StandbySettings Load(string file) {
			try {
				return File.Exists(file) ? StandbySettings.Clamp(JsonSerializer.Deserialize<StandbySettings>(File.ReadAllText(file), StandbyJson.Options) ?? new()) : new();
			} catch (JsonException) {
				return new();
			}
		}
	}
}
