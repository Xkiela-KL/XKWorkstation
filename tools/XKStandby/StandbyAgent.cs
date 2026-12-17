using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Win32;
using XKStandby.Core;

namespace XKStandby;

/// <summary>
/// Hauptschleife: alle 15 Sekunden messen, bewerten, Status schreiben; Vorwarnung zeigen und Standby auslösen.
/// Dateien liegen in C:\ProgramData\XKStandby (settings.json von der Website, status.json/log.jsonl vom Agent,
/// cancel von der Website, requests.txt von der SYSTEM-Hilfsaufgabe).
/// </summary>
internal sealed class StandbyAgent : ApplicationContext {
	private static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan RequestsMaxAge = TimeSpan.FromMinutes(3);
	public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "XKStandby");
	private static readonly string Version = typeof(StandbyAgent).Assembly.GetName().Version?.ToString(3) ?? "dev";

	private readonly Control _ui = new();
	private readonly NotifyIcon _tray;
	private readonly LoadSampler _sampler = new();
	private readonly List<LoadSample> _samples = [];
	private readonly StandbyEngine _engine = new();
	private readonly List<StandbyLogEntry> _log = [];
	private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
	private readonly System.Threading.Timer _timer;
	private readonly object _gate = new();
	private DateTimeOffset _awakeSince = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
	private DateTimeOffset? _localKeepAwake;
	private string? _lastCancel;
	private WarningForm? _warning;
	private bool _running;

	public StandbyAgent() {
		Directory.CreateDirectory(DataDir);
		_ui.CreateControl();
		_lastCancel = ReadText(Path.Combine(DataDir, "cancel"));

		var menu = new ContextMenuStrip();
		menu.Items.Add("1 Stunde wach halten", null, (_, _) => KeepAwakeLocally(TimeSpan.FromHours(1)));
		menu.Items.Add("4 Stunden wach halten", null, (_, _) => KeepAwakeLocally(TimeSpan.FromHours(4)));
		menu.Items.Add("Wach halten aufheben", null, (_, _) => KeepAwakeLocally(null));
		menu.Items.Add(new ToolStripSeparator());
		menu.Items.Add("Statusordner öffnen", null, (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", DataDir)));
		menu.Items.Add("XKStandby beenden (kein automatischer Standby)", null, (_, _) => ExitThread());
		_tray = new NotifyIcon { Icon = SystemIcons.Information, Text = "XKStandby", ContextMenuStrip = menu, Visible = true };

		SystemEvents.PowerModeChanged += OnPowerModeChanged;
		Add("XKStandby gestartet", $"Version {Version}");
		_timer = new System.Threading.Timer(_ => Run(), null, TimeSpan.FromSeconds(2), Tick);
	}

	private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e) {
		if (e.Mode != PowerModes.Resume)
			return;
		lock (_gate) {
			_awakeSince = DateTimeOffset.UtcNow;
			_samples.Clear();
			_engine.Resumed();
		}
		Add("Aufgewacht", "Mindestlaufzeit beginnt");
	}

	private void KeepAwakeLocally(TimeSpan? span) {
		_localKeepAwake = span is { } s ? DateTimeOffset.UtcNow + s : null;
		Add(span is null ? "Wach halten aufgehoben" : "Wach halten", span is null ? "am PC" : $"am PC bis {_localKeepAwake!.Value.ToLocalTime():HH:mm} Uhr");
		ThreadPool.QueueUserWorkItem(_ => Run());
	}

	private void Run() {
		if (!Monitor.TryEnter(_gate))
			return;
		try {
			if (_running)
				return;
			_running = true;
			Evaluate(DateTimeOffset.UtcNow);
		} catch (Exception ex) {
			Add("Fehler", ex.Message);
		} finally {
			_running = false;
			Monitor.Exit(_gate);
		}
	}

	private void Evaluate(DateTimeOffset now) {
		var fileSettings = LoadSettings();
		var settings = fileSettings;
		if (_localKeepAwake is { } local && local > now && (settings.KeepAwakeUntil is null || settings.KeepAwakeUntil < local))
			settings = settings with { KeepAwakeUntil = local };

		_samples.Add(_sampler.Sample(now));
		_samples.RemoveAll(s => now - s.At > TimeSpan.FromSeconds(settings.LoadWindowSeconds + 60));

		var requests = ReadPowerRequests(now);
		var inputs = new ActivityInputs {
			Now = now,
			InputIdleSeconds = Win32.InputIdleSeconds(),
			RemoteSession = Win32.IsRemoteSession(),
			Claude = ReadOrchestrator(),
			Codex = ReadCodex(now),
			PowerRequests = requests,
			Samples = _samples
		};
		var busy = ActivityRules.FindBusy(inputs, settings, out var load);

		// Abbrechen von der Website oder vom Handy.
		var cancel = ReadText(Path.Combine(DataDir, "cancel"));
		if (cancel is not null && cancel != _lastCancel) {
			_lastCancel = cancel;
			var by = cancel.Split('|').ElementAtOrDefault(1) ?? "Website";
			if (_engine.Cancel(now, by)) {
				CloseWarning();
				Add("Vorwarnung abgebrochen", $"von {by} – Countdown beginnt von vorn");
			}
		}

		var before = _engine.Phase;
		var command = _engine.Tick(now, busy, settings, _awakeSince, inputs.InputIdleSeconds);
		var quietFor = _engine.CalmSince is { } calm ? ActivityRules.Fmt((int)(now - calm).TotalSeconds) : "?";
		var actionName = settings.Action == "hibernate" ? "den Ruhezustand" : "Standby";
		switch (command) {
			case EngineCommand.ShowWarning:
				Add("Vorwarnung", $"Seit {quietFor} keine Eingabe und keine Arbeit – {actionName} in {(int)Math.Round((_engine.WarningUntil!.Value - now).TotalSeconds)} s (Countdown {settings.IdleMinutes} Min)");
				ShowWarning(_engine.WarningUntil!.Value, actionName);
				break;
			case EngineCommand.CloseWarning:
				CloseWarning();
				Add("Vorwarnung abgebrochen", _engine.LastMessage ?? "");
				break;
			case EngineCommand.LogTest:
				Add("Testmodus: jetzt wäre Standby ausgelöst worden", $"Countdown {settings.IdleMinutes} Min abgelaufen – seit {quietFor} keine Eingabe und keine Arbeit ({Describe(load)})");
				break;
			case EngineCommand.Sleep:
				CloseWarning();
				Add(settings.Action == "hibernate" ? "Ruhezustand ausgelöst" : "Standby ausgelöst", $"Countdown {settings.IdleMinutes} Min abgelaufen, keine Eingabe und keine Arbeit ({Describe(load)})");
				break;
		}
		if (before != _engine.Phase && command == EngineCommand.None && before is StandbyPhase.Holding && _engine.Phase == StandbyPhase.Calm)
			Add("Mindestlaufzeit vorbei", "es wird geprüft, ob noch etwas arbeitet");

		WriteStatus(now, fileSettings, busy, load, inputs.InputIdleSeconds, requests);
		UpdateTray(busy);
		ScheduleNext(now, settings);

		if (command == EngineCommand.Sleep) {
			Thread.Sleep(1000);
			if (!Win32.Suspend(settings.Action == "hibernate"))
				Add("Standby fehlgeschlagen", $"Windows-Fehler {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
		}
	}

	/// <summary>Steht Vorwarnung oder Standby vor der nächsten regulären Prüfung an, genau dann prüfen.</summary>
	private void ScheduleNext(DateTimeOffset now, StandbySettings settings) {
		var due = _engine.NextDue(settings) is { } d ? d - now : Tick;
		if (due < Tick)
			_timer.Change(due < TimeSpan.FromMilliseconds(500) ? TimeSpan.FromMilliseconds(500) : due, Tick);
	}

	private static string Describe(LoadMetrics? l) =>
		l is null ? "Last unbekannt" : $"CPU {l.CpuPercent:0} %, GPU {l.GpuPercent:0} %, Disk {l.DiskMBps:0.0} MB/s, Netz {l.NetMBps:0.00} MB/s";

	private void ShowWarning(DateTimeOffset until, string actionName) => _ui.BeginInvoke(() => {
		_warning?.Close();
		_warning = new WarningForm(until, actionName);
		_warning.Cancelled += () => {
			lock (_gate)
				_engine.Cancel(DateTimeOffset.UtcNow, "Pop-up am PC");
			Add("Vorwarnung abgebrochen", "am PC – Countdown beginnt von vorn");
		};
		_warning.FormClosed += (_, _) => _warning = null;
		_warning.Show();
	});

	private void CloseWarning() => _ui.BeginInvoke(() => _warning?.Close());

	private void UpdateTray(IReadOnlyList<BusyReason> busy) {
		var text = _engine.Phase switch {
			StandbyPhase.Off => "Automatik aus",
			StandbyPhase.Holding => "Mindestlaufzeit",
			StandbyPhase.KeepAwake => "Wach halten aktiv",
			StandbyPhase.Busy => $"Arbeitet: {busy.FirstOrDefault()?.What}",
			StandbyPhase.Calm => "Alles ruhig – Countdown läuft",
			StandbyPhase.Warning => "Vorwarnung läuft",
			StandbyPhase.TestFired => "Testmodus: hätte ausgelöst",
			_ => _engine.Phase.ToString()
		};
		text = $"XKStandby: {text}";
		_ui.BeginInvoke(() => _tray.Text = text.Length > 127 ? text[..127] : text);
	}

	private StandbySettings LoadSettings() {
		try {
			var file = Path.Combine(DataDir, "settings.json");
			return File.Exists(file)
				? StandbySettings.Clamp(JsonSerializer.Deserialize<StandbySettings>(File.ReadAllText(file), StandbyJson.Options) ?? new())
				: new StandbySettings();
		} catch (Exception ex) {
			// Kaputte Einstellungen: lieber gar nichts auslösen.
			Add("Einstellungen nicht lesbar", ex.Message);
			return new StandbySettings { Enabled = false };
		}
	}

	private static IReadOnlyList<string>? ReadPowerRequests(DateTimeOffset now) {
		try {
			var file = Path.Combine(DataDir, "requests.txt");
			if (!File.Exists(file) || now.UtcDateTime - File.GetLastWriteTimeUtc(file) > RequestsMaxAge)
				return null;
			var text = File.ReadAllText(file);
			// Die Hilfsaufgabe schreibt bei Erfolg immer mindestens die Abschnittsüberschriften.
			return text.Contains("SYSTEM:", StringComparison.Ordinal) ? PowerRequestsParser.Parse(text) : null;
		} catch {
			return null;
		}
	}

	private static IReadOnlyList<BusyReason>? ReadCodex(DateTimeOffset now) {
		try {
			return CodexActivity.Scan(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions"), now);
		} catch {
			return null;
		}
	}

	private IReadOnlyList<BusyReason>? ReadOrchestrator() {
		try {
			var secrets = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".xkorchestrator", "secrets.json");
			using var doc = JsonDocument.Parse(File.ReadAllText(secrets));
			var token = doc.RootElement.GetProperty("machineToken").GetString();
			using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5091/api/v1/snapshot");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
			using var response = _http.Send(request);
			if (!response.IsSuccessStatusCode)
				return null;
			using var stream = response.Content.ReadAsStream();
			using var snapshot = JsonDocument.Parse(stream);
			return OrchestratorActivity.FromSnapshot(snapshot.RootElement);
		} catch {
			return null;
		}
	}

	private void WriteStatus(DateTimeOffset now, StandbySettings settings, IReadOnlyList<BusyReason> busy, LoadMetrics? load, int inputIdle,
		IReadOnlyList<string>? requests) {
		StandbyLogEntry[] log;
		lock (_log)
			log = _log.TakeLast(40).Reverse().ToArray();
		var status = new StandbyStatus {
			UpdatedUtc = now, AgentVersion = Version, Phase = _engine.Phase, Settings = settings,
			LocalKeepAwakeUntil = _localKeepAwake is { } k && k > now ? k : null,
			CalmSince = _engine.CalmSince, FiresAt = _engine.FiresAt(settings), WarningUntil = _engine.WarningUntil,
			AwakeSince = _awakeSince, Busy = busy, Load = load, InputIdleSeconds = inputIdle,
			PowerRequests = requests ?? [], Log = log
		};
		var file = Path.Combine(DataDir, "status.json");
		var temp = file + ".tmp";
		File.WriteAllText(temp, JsonSerializer.Serialize(status, StandbyJson.Options));
		File.Move(temp, file, overwrite: true);
	}

	private void Add(string title, string detail) {
		var entry = new StandbyLogEntry(DateTimeOffset.UtcNow, title, detail);
		lock (_log) {
			_log.Add(entry);
			if (_log.Count > 200)
				_log.RemoveRange(0, _log.Count - 200);
			try {
				var file = Path.Combine(DataDir, "log.jsonl");
				if (File.Exists(file) && new FileInfo(file).Length > 1_000_000)
					File.Move(file, file + ".old", overwrite: true);
				File.AppendAllText(file, JsonSerializer.Serialize(entry, StandbyJson.Options).ReplaceLineEndings(" ") + Environment.NewLine);
			} catch { /* Protokoll ist nur Beiwerk */ }
		}
	}

	private static string? ReadText(string file) {
		try {
			return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
		} catch {
			return null;
		}
	}

	protected override void ExitThreadCore() {
		SystemEvents.PowerModeChanged -= OnPowerModeChanged;
		_timer.Dispose();
		_tray.Visible = false;
		_tray.Dispose();
		_sampler.Dispose();
		Add("XKStandby beendet", "kein automatischer Standby mehr");
		base.ExitThreadCore();
	}
}
