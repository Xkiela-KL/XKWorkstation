namespace XKWorkstation.Services {
	/// <summary>
	/// Besucherstatistik von XKStories (stories.xkiela.dev), die als Docker-Container auf demselben Pi läuft.
	/// Gleiches Dateiformat und gleiche Logik wie beim Portfolio; nur Pfad und Merkdatei unterscheiden sich.
	/// </summary>
	public sealed class StoriesStatsService {
		private const string DefaultVisitsPath = "/var/lib/xkstories/visits.json";

		public StoriesStatsService(IConfiguration config, SettingsService settings, ILogger<PortfolioStatsService> logger) {
			Source = new PortfolioStatsService(
				config["Stories:VisitsPath"] is { Length: > 0 } path ? path : DefaultVisitsPath,
				Path.Combine(settings.DataDirectory, "stories-lastseen.json"),
				logger);
		}

		public PortfolioStatsService Source { get; }
	}
}
