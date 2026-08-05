namespace XKWorkstation.Models {
	public sealed class QuickLink {
		public string Title { get; set; } = "";
		public string Url { get; set; } = "";
	}

	public sealed class ClaudeProject {
		public string Title { get; set; } = "";
		public string Path { get; set; } = "";
	}

	public sealed class WorkstationSettings {
		public string Name { get; set; } = "My Workstation";
		public string Host { get; set; } = "";
		public string MacAddress { get; set; } = "";
		public string SshUser { get; set; } = "";
		public int SshPort { get; set; } = 22;

		/// <summary>Ping-Intervall der Statusüberwachung in Sekunden.</summary>
		public int PollIntervalSeconds { get; set; } = 5;

		/// <summary>Durchschnittlicher Verbrauch der Workstation in Watt (für die Kostenschätzung).</summary>
		public double AvgWatts { get; set; } = 350;

		/// <summary>Strompreis in € pro kWh.</summary>
		public double PricePerKwh { get; set; } = 0.32;

		public bool DailySleepEnabled { get; set; }
		public TimeOnly DailySleepTime { get; set; } = new(23, 30);
		public PowerAction DailySleepAction { get; set; } = PowerAction.Sleep;

		public List<QuickLink> QuickLinks { get; set; } = new();
		public List<ClaudeProject> ClaudeProjects { get; set; } = new();
	}
}
