namespace XKWorkstation.Models {
	public enum TransientState {
		None,
		Waking,
		Stopping
	}

	/// <summary>Ein zusammenhängender Online-Zeitraum der Workstation.</summary>
	public sealed class UptimeSession {
		public DateTimeOffset Start { get; set; }
		public DateTimeOffset LastSeen { get; set; }
		public DateTimeOffset? End { get; set; }
	}

	public sealed class MonitorPersistState {
		public List<UptimeSession> Sessions { get; set; } = new();
		public DateOnly? LastAutoSleepDate { get; set; }
	}

	public sealed record RemoteInfo(
		string? ComputerName,
		DateTimeOffset? BootTimeUtc,
		double? CpuLoadPercent,
		double? MemUsedPercent,
		DateTimeOffset QueriedAt);

	public sealed record DayStat(DateOnly Day, double Hours);
}
