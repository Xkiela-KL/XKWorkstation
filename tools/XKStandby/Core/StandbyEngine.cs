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
		// Maus/Tastatur ist hier bewusst kein Blocker mit eigener Frist: Die letzte Eingabe setzt den einen
		// gemeinsamen Countdown der StandbyEngine zurück (siehe StandbyEngine.Tick).
		var busy = new List<BusyReason>();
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
/// Zustandsautomat des Standby-Mechanismus (ohne Windows-Abhängigkeiten, damit testbar).
/// Es gibt genau einen Countdown über <see cref="StandbySettings.IdleMinutes"/>: Er startet bei der letzten Maus-/Tastatureingabe
/// bzw. dann, wenn der letzte sonstige Blocker (Claude, Codex, Last, Windows, Fernzugriff, unbekannter Status) weg ist –
/// je nachdem, was später war. Die Vorwarnung belegt die letzten <see cref="StandbySettings.WarningSeconds"/> davon.
/// Jede Aktivität, jede neue Eingabe und jedes "Abbrechen" setzt den Countdown zurück.
/// </summary>
public sealed class StandbyEngine {
	/// <summary>So viel Unschärfe hat die aus Sekunden berechnete Eingabezeit.</summary>
	private static readonly TimeSpan InputJitter = TimeSpan.FromSeconds(2);

	public StandbyPhase Phase { get; private set; } = StandbyPhase.Off;
	/// <summary>Start des Countdowns (späteres von "Blocker weg" und "letzte Eingabe").</summary>
	public DateTimeOffset? CalmSince { get; private set; }
	public DateTimeOffset? WarningUntil { get; private set; }
	public DateTimeOffset? WarningStarted { get; private set; }
	public string? LastMessage { get; private set; }
	/// <summary>Seit wann keine sonstigen Blocker mehr da sind (oder seit dem letzten "Abbrechen").</summary>
	private DateTimeOffset? _quietSince;
	private DateTimeOffset? _testFiredFor;

	/// <summary>Ende des Countdowns = Standby.</summary>
	public DateTimeOffset? FiresAt(StandbySettings s) => CalmSince is { } c ? c + TimeSpan.FromMinutes(s.IdleMinutes) : null;

	/// <summary>Länge der Vorwarnung innerhalb des Countdowns (nie länger als der Countdown selbst).</summary>
	public static TimeSpan WarningLead(StandbySettings s) =>
		TimeSpan.FromSeconds(Math.Min(s.WarningSeconds, s.IdleMinutes * 60));

	/// <summary>Wann der Agent spätestens wieder prüfen muss, damit Vorwarnung und Standby pünktlich kommen.</summary>
	public DateTimeOffset? NextDue(StandbySettings s) => Phase switch {
		StandbyPhase.Calm when FiresAt(s) is { } f => s.TestMode ? f : f - WarningLead(s),
		StandbyPhase.Warning => WarningUntil,
		_ => null
	};

	/// <summary>Neu bewerten. <paramref name="busy"/> leer = alles ruhig; <paramref name="inputIdleSeconds"/> = Sekunden seit der letzten Eingabe.</summary>
	public EngineCommand Tick(DateTimeOffset now, IReadOnlyList<BusyReason> busy, StandbySettings s, DateTimeOffset awakeSince, int inputIdleSeconds) {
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

		var lastInput = now - TimeSpan.FromSeconds(Math.Max(0, inputIdleSeconds));
		_quietSince ??= now;
		var start = lastInput > _quietSince.Value ? lastInput : _quietSince.Value;

		if (Phase == StandbyPhase.Warning) {
			if (lastInput > WarningStarted!.Value + InputJitter) {
				// Jemand hat während der Vorwarnung Maus/Tastatur benutzt: Countdown beginnt bei dieser Eingabe neu.
				CalmSince = start;
				WarningUntil = null;
				WarningStarted = null;
				Phase = StandbyPhase.Calm;
				LastMessage = "Vorwarnung abgebrochen: Maus/Tastatur benutzt";
				return EngineCommand.CloseWarning;
			}
			if (now >= WarningUntil) {
				Reset(StandbyPhase.Sleeping);
				return EngineCommand.Sleep;
			}
			return EngineCommand.None;
		}

		// Kleine Schwankungen der berechneten Eingabezeit sollen den Countdown nicht verschieben.
		if (CalmSince is not { } previous || start > previous + InputJitter || start < previous)
			CalmSince = start;
		var fires = CalmSince.Value + TimeSpan.FromMinutes(s.IdleMinutes);

		if (Phase == StandbyPhase.TestFired) {
			// Im Testmodus einmal pro Ruhephase protokollieren; erst nach erneuter Aktivität/Eingabe wieder.
			if (_testFiredFor == CalmSince)
				return EngineCommand.None;
			_testFiredFor = null;
		}

		Phase = StandbyPhase.Calm;
		if (s.TestMode) {
			if (now < fires)
				return EngineCommand.None;
			Phase = StandbyPhase.TestFired;
			_testFiredFor = CalmSince;
			return EngineCommand.LogTest;
		}

		var lead = WarningLead(s);
		if (now < fires - lead)
			return EngineCommand.None;
		Phase = StandbyPhase.Warning;
		WarningStarted = now;
		// Kam die Prüfung verspätet (z. B. PC ausgelastet), trotzdem die volle Vorwarnung zeigen.
		WarningUntil = fires - now >= lead - TimeSpan.FromSeconds(5) ? fires : now + lead;
		return EngineCommand.ShowWarning;
	}

	/// <summary>Abbrechen (Pop-up, Website, Handy): Countdown beginnt von vorn.</summary>
	public bool Cancel(DateTimeOffset now, string by) {
		var was = Phase;
		_quietSince = now;
		CalmSince = now;
		WarningUntil = null;
		WarningStarted = null;
		_testFiredFor = null;
		Phase = StandbyPhase.Calm;
		LastMessage = $"Abgebrochen ({by})";
		return was == StandbyPhase.Warning;
	}

	/// <summary>Nach dem Aufwachen: alles von vorn.</summary>
	public void Resumed() => Reset(StandbyPhase.Holding);

	private void Reset(StandbyPhase phase) {
		Phase = phase;
		_quietSince = null;
		_testFiredFor = null;
		CalmSince = null;
		WarningUntil = null;
		WarningStarted = null;
	}
}
