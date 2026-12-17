using System.Text.Json;
using System.Text.Json.Serialization;

namespace XKStandby.Core;

/// <summary>
/// Einstellungen des eigenen Standby-Mechanismus. Werden von der Website (Pi) per SSH nach
/// C:\ProgramData\XKStandby\settings.json geschrieben; der Agent liest sie bei jeder Prüfung neu.
/// </summary>
public sealed record StandbySettings {
	/// <summary>Aus: Der Agent misst und meldet nur, löst aber nie etwas aus.</summary>
	public bool Enabled { get; init; }
	/// <summary>Testmodus: Statt Standby wird nur protokolliert, dass jetzt ausgelöst worden wäre.</summary>
	public bool TestMode { get; init; } = true;
	/// <summary>Der eine Countdown: so lange muss am Stück alles ruhig sein (keine Eingabe, keine Arbeit), Vorwarnung eingeschlossen.</summary>
	public int IdleMinutes { get; init; } = 5;
	/// <summary>Länge der Vorwarnung (Pop-up mit Countdown) – die letzten Sekunden des Countdowns.</summary>
	public int WarningSeconds { get; init; } = 60;
	/// <summary>Mindestlaufzeit nach Start oder Aufwachen.</summary>
	public int MinUptimeMinutes { get; init; } = 15;
	/// <summary>"sleep" (Standby S3) oder "hibernate" (Ruhezustand).</summary>
	public string Action { get; init; } = "sleep";
	/// <summary>Bis hierhin wird nie ausgelöst ("Wach halten bis …").</summary>
	public DateTimeOffset? KeepAwakeUntil { get; init; }

	public double CpuPercent { get; init; } = 15;
	public double GpuPercent { get; init; } = 10;
	public double DiskMBps { get; init; } = 5;
	public double NetMBps { get; init; } = 1;
	/// <summary>Über diesen Zeitraum wird die Last gemittelt.</summary>
	public int LoadWindowSeconds { get; init; } = 120;
	/// <summary>Energieanforderungen, die diesen Text enthalten, zählen nicht (z. B. ein dauerhaft offener Audiotreiber).</summary>
	public List<string> IgnoreRequests { get; init; } = [];

	public static StandbySettings Clamp(StandbySettings s) => s with {
		IdleMinutes = Math.Clamp(s.IdleMinutes, 1, 240),
		// Die Vorwarnung liegt innerhalb des Countdowns, kann also nicht länger sein als er.
		WarningSeconds = Math.Clamp(s.WarningSeconds, 10, Math.Min(900, Math.Clamp(s.IdleMinutes, 1, 240) * 60)),
		MinUptimeMinutes = Math.Clamp(s.MinUptimeMinutes, 0, 240),
		LoadWindowSeconds = Math.Clamp(s.LoadWindowSeconds, 30, 900),
		Action = s.Action == "hibernate" ? "hibernate" : "sleep",
		IgnoreRequests = s.IgnoreRequests ?? []
	};
}

/// <summary>Ein Grund, warum der PC gerade nicht schlafen darf.</summary>
public sealed record BusyReason(string Kind, string What);

public enum StandbyPhase {
	/// <summary>Automatik ausgeschaltet (es wird nur gemessen).</summary>
	Off,
	/// <summary>Mindestlaufzeit nach Start/Aufwachen.</summary>
	Holding,
	/// <summary>"Wach halten bis …" aktiv.</summary>
	KeepAwake,
	/// <summary>Etwas arbeitet.</summary>
	Busy,
	/// <summary>Alles ruhig, Countdown läuft.</summary>
	Calm,
	/// <summary>Vorwarnung läuft, Pop-up ist offen.</summary>
	Warning,
	/// <summary>Testmodus: Wartezeit abgelaufen, es wurde nur protokolliert.</summary>
	TestFired,
	/// <summary>Standby wurde ausgelöst.</summary>
	Sleeping
}

public sealed record LoadMetrics(double CpuPercent, double GpuPercent, double DiskMBps, double NetMBps, int Samples);

/// <summary>Was der Agent nach jeder Prüfung nach status.json schreibt (die Website liest das).</summary>
public sealed record StandbyStatus {
	public DateTimeOffset UpdatedUtc { get; init; }
	public string AgentVersion { get; init; } = "";
	public StandbyPhase Phase { get; init; }
	public StandbySettings Settings { get; init; } = new();
	public DateTimeOffset? CalmSince { get; init; }
	public DateTimeOffset? FiresAt { get; init; }
	public DateTimeOffset? WarningUntil { get; init; }
	public DateTimeOffset? AwakeSince { get; init; }
	/// <summary>"Wach halten" direkt am PC (Tray-Menü), zusätzlich zu den Einstellungen der Website.</summary>
	public DateTimeOffset? LocalKeepAwakeUntil { get; init; }
	public IReadOnlyList<BusyReason> Busy { get; init; } = [];
	public LoadMetrics? Load { get; init; }
	public int InputIdleSeconds { get; init; }
	public IReadOnlyList<string> PowerRequests { get; init; } = [];
	public IReadOnlyList<StandbyLogEntry> Log { get; init; } = [];
}

public sealed record StandbyLogEntry(DateTimeOffset At, string Title, string Detail);

public static class StandbyJson {
	public static readonly JsonSerializerOptions Options = Create();

	private static JsonSerializerOptions Create() {
		var o = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
		o.Converters.Add(new JsonStringEnumConverter());
		return o;
	}
}
