namespace XKWorkstation.Models {
	/// <summary>
	/// Spiegel des Formats von /var/lib/portfolio/visits.json (Portfolio.Web VisitCounter).
	/// Tages-Schlüssel sind UTC-Daten im Format yyyy-MM-dd.
	/// </summary>
	public sealed class PortfolioVisitStatistics {
		public DateTimeOffset? UpdatedUtc { get; set; }
		public long PageViews { get; set; }
		public long QrScans { get; set; }
		public SortedDictionary<string, PortfolioDailyVisits> Days { get; set; } = new();
	}

	public sealed class PortfolioDailyVisits {
		public long PageViews { get; set; }
		public long QrScans { get; set; }
		public SortedDictionary<string, long> Paths { get; set; } = new();
	}

	public sealed record PortfolioPathRow(string Path, long Count, long Delta);

	public sealed record PortfolioDayRow(
		DateOnly Date,
		long PageViews,
		long QrScans,
		long PageViewsDelta,
		long QrScansDelta,
		IReadOnlyList<PortfolioPathRow> Paths) {
		public bool HasNews => PageViewsDelta > 0 || QrScansDelta > 0;
	}

	/// <summary>Aufbereitete Statistik eines Abrufs inkl. Änderungen seit dem vorherigen Abruf.</summary>
	public sealed record PortfolioReport(
		DateTimeOffset FetchedAt,
		DateTimeOffset? FileUpdatedUtc,
		long PageViews,
		long QrScans,
		long PageViewsDelta,
		long QrScansDelta,
		DateTimeOffset? PreviousFetchedAt,
		IReadOnlyList<PortfolioDayRow> Days);
}
