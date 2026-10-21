using XKWorkstation.Models.Orchestration;

namespace XKWorkstation.Services.Orchestration {
	/// <summary>
	/// Hält die letzte Momentaufnahme des Windows-Orchestrators. Eine Unterbrechung gibt nichts frei:
	/// bei Ausfall wird der letzte Stand als veraltet angezeigt, nie als "frei".
	/// </summary>
	public sealed class OrchestratorProjection : BackgroundService {
		private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(15);
		private static readonly TimeSpan OfflineAfter = TimeSpan.FromMinutes(2);

		private readonly OrchestratorClient _client;
		private readonly OrchestratorOptions _options;
		private readonly ILogger<OrchestratorProjection> _log;

		public HostSnapshot? Latest { get; private set; }
		public DateTimeOffset? LastSuccess { get; private set; }
		public DateTimeOffset? LastAttempt { get; private set; }

		public event Action? Changed;

		public OrchestratorProjection(OrchestratorClient client, OrchestratorOptions options, ILogger<OrchestratorProjection> log) {
			_client = client;
			_options = options;
			_log = log;
		}

		public bool Configured => _client.Configured;

		public OrchestratorConnection Connection {
			get {
				if (!_client.Configured)
					return OrchestratorConnection.Disabled;
				if (LastSuccess is not { } ok)
					return LastAttempt is null ? OrchestratorConnection.Unknown : OrchestratorConnection.Offline;
				var age = DateTimeOffset.UtcNow - ok;
				return age < StaleAfter ? OrchestratorConnection.Connected : age < OfflineAfter ? OrchestratorConnection.Stale : OrchestratorConnection.Offline;
			}
		}

		public bool IsConnected => Connection == OrchestratorConnection.Connected;

		public ProjectSnapshot? Project(string id) =>
			Latest?.Projects.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

		/// <summary>Sofortige Aktualisierung nach einem Befehl.</summary>
		public async Task RefreshAsync(CancellationToken ct = default) {
			LastAttempt = DateTimeOffset.UtcNow;
			var snapshot = await _client.GetSnapshotAsync(ct);
			var before = Connection;
			if (snapshot is not null) {
				var changed = Latest is null || snapshot.Sequence != Latest.Sequence || snapshot.Epoch != Latest.Epoch;
				Latest = snapshot;
				LastSuccess = DateTimeOffset.UtcNow;
				if (changed || before != OrchestratorConnection.Connected)
					Changed?.Invoke();
			} else if (before != Connection || Connection != OrchestratorConnection.Connected) {
				Changed?.Invoke();
			}
		}

		protected override async Task ExecuteAsync(CancellationToken ct) {
			if (!_client.Configured) {
				_log.LogInformation("XKOrchestrator ist nicht eingerichtet (kein Token) – Projects-Ansicht bleibt deaktiviert.");
				return;
			}
			while (!ct.IsCancellationRequested) {
				try {
					await RefreshAsync(ct);
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					_log.LogWarning(ex, "Orchestrator-Projektion fehlgeschlagen");
				}
				await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(_options.PollSeconds, 1, 60)), ct);
			}
		}
	}
}
