namespace XKStandby.Core;

/// <summary>Ein Messpunkt der Systemlast.</summary>
public sealed record LoadSample(DateTimeOffset At, double CpuPercent, double GpuPercent, double DiskBytesPerSec, double NetBytesPerSec);

/// <summary>
/// Alles, was bei einer Prüfung gemessen wurde. <c>null</c> heißt "nicht messbar" und zählt als "arbeitet" –
/// im Zweifel bleibt der PC an.
/// </summary>
public sealed record ActivityInputs {
	public required DateTimeOffset Now { get; init; }
	public required int InputIdleSeconds { get; init; }
	public bool RemoteSession { get; init; }
	public IReadOnlyList<BusyReason>? Claude { get; init; }
	public IReadOnlyList<BusyReason>? Codex { get; init; }
	public IReadOnlyList<string>? PowerRequests { get; init; }
	public IReadOnlyList<LoadSample> Samples { get; init; } = [];
}

public static class ActivityRules {
	/// <summary>Mittelwerte der Last im Fenster; null, wenn das Fenster noch nicht genug Messpunkte hat.</summary>
	public static LoadMetrics? Average(IReadOnlyList<LoadSample> samples, DateTimeOffset now, int windowSeconds) {
		var window = samples.Where(s => now - s.At <= TimeSpan.FromSeconds(windowSeconds)).ToList();
		// Mindestens 3/4 des Fensters muss belegt sein (nach dem Start oder Aufwachen erst einmal sammeln).
		if (window.Count < 3 || now - window.Min(s => s.At) < TimeSpan.FromSeconds(windowSeconds * 0.75))
			return null;
		return new LoadMetrics(window.Average(s => s.CpuPercent), window.Average(s => s.GpuPercent),
			window.Average(s => s.DiskBytesPerSec) / 1_000_000, window.Average(s => s.NetBytesPerSec) / 1_000_000, window.Count);
	}

	public static IReadOnlyList<string> RelevantRequests(IReadOnlyList<string> requests, StandbySettings s) =>
		requests.Where(r => !s.IgnoreRequests.Any(i => i.Length > 0 && r.Contains(i, StringComparison.OrdinalIgnoreCase))).ToList();

	/// <summary>Alle Gründe, warum gerade nicht geschlafen werden darf. Leer = alles ruhig.</summary>
	public static List<BusyReason> FindBusy(ActivityInputs i, StandbySettings s, out LoadMetrics? load) {
		var busy = new List<BusyReason>();
		if (i.InputIdleSeconds < s.InputIdleMinutes * 60)
			busy.Add(new("Eingabe", $"Maus/Tastatur vor {Fmt(i.InputIdleSeconds)} benutzt"));
		if (i.RemoteSession)
			busy.Add(new("Fernzugriff", "Remotedesktop-Verbindung aktiv"));

		if (i.Claude is null)
			busy.Add(new("Claude", "Orchestrator nicht erreichbar – Claude-Arbeit nicht prüfbar"));
		else
			busy.AddRange(i.Claude);

		if (i.Codex is null)
			busy.Add(new("Codex", "Codex-Sitzungen nicht lesbar"));
		else
			busy.AddRange(i.Codex);

		if (i.PowerRequests is null)
			busy.Add(new("Windows", "Energieanforderungen nicht lesbar (Hilfsaufgabe fehlt oder veraltet)"));
		else
			busy.AddRange(RelevantRequests(i.PowerRequests, s).Select(r => new BusyReason("Windows", r)));

		load = Average(i.Samples, i.Now, s.LoadWindowSeconds);
		if (load is null)
			busy.Add(new("Last", "Last wird noch gemessen"));
		else {
			if (load.CpuPercent > s.CpuPercent)
				busy.Add(new("Last", $"CPU {load.CpuPercent:0} % (Grenze {s.CpuPercent:0} %)"));
			if (load.GpuPercent > s.GpuPercent)
				busy.Add(new("Last", $"GPU {load.GpuPercent:0} % (Grenze {s.GpuPercent:0} %)"));
			if (load.DiskMBps > s.DiskMBps)
				busy.Add(new("Last", $"Datenträger {load.DiskMBps:0.0} MB/s (Grenze {s.DiskMBps:0.#} MB/s)"));
			if (load.NetMBps > s.NetMBps)
				busy.Add(new("Last", $"Netzwerk {load.NetMBps:0.00} MB/s (Grenze {s.NetMBps:0.##} MB/s)"));
		}
		return busy;
	}

	public static string Fmt(int seconds) => seconds < 120 ? $"{seconds} s" : $"{seconds / 60} Min";
}

/// <summary>Was der Agent nach einer Prüfung tun soll.</summary>
public enum EngineCommand { None, ShowWarning, CloseWarning, Sleep, LogTest }

/// <summary>
/// Zustandsautomat des Standby-Mechanismus (ohne Windows-Abhängigkeiten, damit testbar):
/// ruhig seit … → nach der Wartezeit Vorwarnung → nach Ablauf (und erneuter Prüfung) Standby.
/// Jede Aktivität, jede Eingabe und jedes "Abbrechen" setzt die Wartezeit zurück.
/// </summary>
public sealed class StandbyEngine {
	public StandbyPhase Phase { get; private set; } = StandbyPhase.Off;
	public DateTimeOffset? CalmSince { get; private set; }
	public DateTimeOffset? WarningUntil { get; private set; }
	public DateTimeOffset? WarningStarted { get; private set; }
	public string? LastMessage { get; private set; }

	public DateTimeOffset? FiresAt(StandbySettings s) => CalmSince is { } c ? c + TimeSpan.FromMinutes(s.IdleMinutes) : null;

	/// <summary>Neu bewerten. <paramref name="busy"/> leer = alles ruhig.</summary>
	public EngineCommand Tick(DateTimeOffset now, IReadOnlyList<BusyReason> busy, StandbySettings s, DateTimeOffset awakeSince) {
		var wasWarning = Phase == StandbyPhase.Warning;

		StandbyPhase? blocked = !s.Enabled ? StandbyPhase.Off
			: s.KeepAwakeUntil is { } k && now < k ? StandbyPhase.KeepAwake
			: now - awakeSince < TimeSpan.FromMinutes(s.MinUptimeMinutes) ? StandbyPhase.Holding
			: busy.Count > 0 ? StandbyPhase.Busy
			: null;

		if (blocked is { } b) {
			Reset(b);
			if (wasWarning) {
				LastMessage = b == StandbyPhase.Busy ? $"Vorwarnung abgebrochen: {busy[0].What}" : "Vorwarnung abgebrochen";
				return EngineCommand.CloseWarning;
			}
			return EngineCommand.None;
		}

		switch (Phase) {
			case StandbyPhase.Warning:
				if (now >= WarningUntil) {
					Reset(StandbyPhase.Sleeping);
					return EngineCommand.Sleep;
				}
				return EngineCommand.None;
			case StandbyPhase.TestFired:
				// Im Testmodus einmal pro Ruhephase protokollieren; erst nach erneuter Aktivität wieder.
				return EngineCommand.None;
			default:
				CalmSince ??= now;
				Phase = StandbyPhase.Calm;
				if (now - CalmSince < TimeSpan.FromMinutes(s.IdleMinutes))
					return EngineCommand.None;
				if (s.TestMode) {
					Phase = StandbyPhase.TestFired;
					return EngineCommand.LogTest;
				}
				Phase = StandbyPhase.Warning;
				WarningStarted = now;
				WarningUntil = now + TimeSpan.FromSeconds(s.WarningSeconds);
				return EngineCommand.ShowWarning;
		}
	}

	/// <summary>Abbrechen (Pop-up, Website, Handy): Wartezeit beginnt von vorn.</summary>
	public bool Cancel(DateTimeOffset now, string by) {
		var was = Phase;
		CalmSince = now;
		WarningUntil = null;
		WarningStarted = null;
		Phase = StandbyPhase.Calm;
		LastMessage = $"Abgebrochen ({by})";
		return was == StandbyPhase.Warning;
	}

	/// <summary>Nach dem Aufwachen: alles von vorn.</summary>
	public void Resumed() => Reset(StandbyPhase.Holding);

	private void Reset(StandbyPhase phase) {
		Phase = phase;
		CalmSince = null;
		WarningUntil = null;
		WarningStarted = null;
	}
}
