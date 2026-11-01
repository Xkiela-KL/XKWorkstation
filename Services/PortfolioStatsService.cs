using System.Globalization;
using System.Text.Json;
using XKWorkstation.Models;

namespace XKWorkstation.Services {
	/// <summary>
	/// Liest die Besucherstatistik der Portfolio-Seite, die auf demselben Pi läuft - nur auf
	/// Anforderung, es gibt bewusst keine periodische Abfrage. Der Stand des letzten Abrufs wird
	/// gespeichert, damit neue Aufrufe beim nächsten Abruf hervorgehoben werden können.
	/// </summary>
	public sealed class PortfolioStatsService {
		private const string DefaultVisitsPath = "/var/lib/portfolio/visits.json";

		private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
			WriteIndented = true
		};

		private readonly string _visitsPath;
		private readonly string _lastSeenFile;
		private readonly SemaphoreSlim _lock = new(1, 1);
		private readonly ILogger<PortfolioStatsService> _logger;

		public PortfolioStatsService(IConfiguration config, SettingsService settings, ILogger<PortfolioStatsService> logger)
			: this(config["Portfolio:VisitsPath"] is { Length: > 0 } path ? path : DefaultVisitsPath,
				Path.Combine(settings.DataDirectory, "portfolio-lastseen.json"), logger) {
		}

		/// <summary>Für andere Seiten mit demselben Dateiformat (z. B. XKStories, siehe <see cref="StoriesStatsService"/>).</summary>
		internal PortfolioStatsService(string visitsPath, string lastSeenFile, ILogger<PortfolioStatsService> logger) {
			_logger = logger;
			_visitsPath = visitsPath;
			_lastSeenFile = lastSeenFile;
		}

		public string VisitsPath => _visitsPath;

		public async Task<(PortfolioReport? Report, string? Error)> FetchAsync() {
			await _lock.WaitAsync();
			try {
				PortfolioVisitStatistics current;
				try {
					if (!File.Exists(_visitsPath))
						return (null, $"Datei nicht gefunden: {_visitsPath}");

					await using var stream = new FileStream(_visitsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
					current = await JsonSerializer.DeserializeAsync<PortfolioVisitStatistics>(stream, JsonOptions)
						?? new PortfolioVisitStatistics();
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
					_logger.LogWarning(ex, "Besucherstatistik konnte nicht gelesen werden: {Path}", _visitsPath);
					return (null, $"Statistik konnte nicht gelesen werden: {ex.Message}");
				}

				var previous = await LoadLastSeenAsync();
				var fetchedAt = DateTimeOffset.Now;
				await SaveLastSeenAsync(new LastSeen(fetchedAt, current));

				return (BuildReport(current, previous, fetchedAt), null);
			}
			finally {
				_lock.Release();
			}
		}

		private static PortfolioReport BuildReport(PortfolioVisitStatistics current, LastSeen? previous, DateTimeOffset fetchedAt) {
			var prev = previous?.Stats;

			// Ohne vorherigen Abruf gibt es nichts zu vergleichen - dann wird nichts als neu markiert.
			long Delta(long now, long? before) => prev is null ? 0 : Math.Max(0, now - (before ?? 0));

			var days = new List<PortfolioDayRow>();
			foreach (var (key, day) in current.Days.Reverse()) {
				if (!DateOnly.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
					continue;

				PortfolioDailyVisits? prevDay = null;
				prev?.Days.TryGetValue(key, out prevDay);

				var paths = day.Paths
					.Select(p => new PortfolioPathRow(p.Key, p.Value, Delta(p.Value, prevDay?.Paths.GetValueOrDefault(p.Key))))
					.OrderByDescending(p => p.Count)
					.ThenBy(p => p.Path, StringComparer.Ordinal)
					.ToList();

				days.Add(new PortfolioDayRow(
					date,
					day.PageViews,
					day.QrScans,
					Delta(day.PageViews, prevDay?.PageViews),
					Delta(day.QrScans, prevDay?.QrScans),
					paths));
			}

			return new PortfolioReport(
				fetchedAt,
				current.UpdatedUtc,
				current.PageViews,
				current.QrScans,
				Delta(current.PageViews, prev?.PageViews),
				Delta(current.QrScans, prev?.QrScans),
				previous?.FetchedAt,
				days);
		}

		private async Task<LastSeen?> LoadLastSeenAsync() {
			try {
				if (!File.Exists(_lastSeenFile))
					return null;
				await using var stream = File.OpenRead(_lastSeenFile);
				return await JsonSerializer.DeserializeAsync<LastSeen>(stream, JsonOptions);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
				_logger.LogWarning(ex, "Letzter Portfolio-Abruf konnte nicht geladen werden.");
				return null;
			}
		}

		private async Task SaveLastSeenAsync(LastSeen lastSeen) {
			try {
				await File.WriteAllTextAsync(_lastSeenFile, JsonSerializer.Serialize(lastSeen, JsonOptions));
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				_logger.LogError(ex, "Letzter Portfolio-Abruf konnte nicht gespeichert werden.");
			}
		}

		private sealed record LastSeen(DateTimeOffset FetchedAt, PortfolioVisitStatistics Stats);
	}
}
