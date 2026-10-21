using XKWorkstation.Models;
using XKWorkstation.Models.Orchestration;

namespace XKWorkstation.Services.Orchestration {
	public enum PowerGateDecision { NotConfigured, Allowed, Blocked, Unreachable }

	public sealed record PowerGateResult(PowerGateDecision Decision, IReadOnlyList<string> Blockers, string? ReservationGroup) {
		public string Describe() => Decision switch {
			PowerGateDecision.Blocked => "Laufende Arbeit auf der Workstation: " + string.Join("; ", Blockers.Take(6)) + (Blockers.Count > 6 ? $" (+{Blockers.Count - 6})" : ""),
			PowerGateDecision.Unreachable => "XKOrchestrator nicht erreichbar – laufende Builds, Agenten und ungespeicherte Editor-Änderungen sind unbekannt.",
			_ => ""
		};
	}

	/// <summary>
	/// Gemeinsame Sicherheitsprüfung für alle Energieaktionen (Buttons, Countdown, täglicher Plan):
	/// fragt den Orchestrator nach Blockern und reserviert bei Freigabe ein Wartungsfenster.
	/// </summary>
	public sealed class PowerGate {
		public static readonly ActorDto ScheduleActor = new("system:schedule", "Workstation-Zeitplan", [ProjectAccess.AdministratorRole]);

		private readonly OrchestratorClient _client;

		public PowerGate(OrchestratorClient client) {
			_client = client;
		}

		public static bool IsGated(PowerAction action) =>
			action is PowerAction.Sleep or PowerAction.Hibernate or PowerAction.Restart or PowerAction.Shutdown;

		public async Task<PowerGateResult> CheckAsync(PowerAction action, ActorDto actor, CancellationToken ct = default) {
			if (!_client.Configured || !IsGated(action))
				return new PowerGateResult(PowerGateDecision.NotConfigured, [], null);
			var check = await _client.CheckMaintenanceAsync(action.ToString().ToLowerInvariant(), reserve: true, actor, ct);
			if (check is null)
				return new PowerGateResult(PowerGateDecision.Unreachable, [], null);
			return check.Allowed
				? new PowerGateResult(PowerGateDecision.Allowed, [], check.ReservationGroup)
				: new PowerGateResult(PowerGateDecision.Blocked, check.Blockers, null);
		}

		public Task ReleaseAsync(string group, ActorDto actor) => _client.ReleaseMaintenanceAsync(group, actor);
	}
}
