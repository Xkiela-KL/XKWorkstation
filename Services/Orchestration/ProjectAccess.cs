using System.Security.Claims;
using XKWorkstation.Models.Orchestration;

namespace XKWorkstation.Services.Orchestration {
	/// <summary>
	/// Projektrollen: Viewer (jeder angemeldete Benutzer) liest, Operator fordert Builds/Neustarts an,
	/// Maintainer (= Administrator) entscheidet Freigaben, startet Claude und klärt Konflikte.
	/// Wird vor jedem Befehl serverseitig geprüft; der Orchestrator prüft zusätzlich selbst.
	/// </summary>
	public static class ProjectAccess {
		public const string OperatorRole = "Operator";
		public const string AdministratorRole = "Administrator";

		public static bool CanView(ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true;

		public static bool CanOperate(ClaimsPrincipal user) =>
			CanView(user) && (user.IsInRole(OperatorRole) || user.IsInRole(AdministratorRole));

		public static bool CanMaintain(ClaimsPrincipal user) => CanView(user) && user.IsInRole(AdministratorRole);

		public static string RoleLabel(ClaimsPrincipal user) =>
			CanMaintain(user) ? "Maintainer" : CanOperate(user) ? "Operator" : "Viewer";

		public static ActorDto Actor(ClaimsPrincipal user) {
			var id = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.Identity?.Name ?? "unbekannt";
			var name = user.Identity?.Name ?? id;
			var roles = user.FindAll(ClaimTypes.Role).Select(c => c.Value).Distinct().ToList();
			return new ActorDto(id, name, roles);
		}
	}

	/// <summary>Befehle an den Orchestrator mit vorgelagerter Rechteprüfung und Protokolleintrag.</summary>
	public sealed class ProjectCommandService {
		private readonly OrchestratorClient _client;
		private readonly OrchestratorProjection _projection;
		private readonly ActionLogService _log;

		public ProjectCommandService(OrchestratorClient client, OrchestratorProjection projection, ActionLogService log) {
			_client = client;
			_projection = projection;
			_log = log;
		}

		public Task<OrchestratorReply> RequestBuildAsync(ClaimsPrincipal user, string projectId, string target, string commit, string idempotencyKey) =>
			Run(user, ProjectAccess.CanOperate, "Build anfordern", $"{target} @ {Short(commit)}",
				a => _client.SubmitJobAsync(projectId, "Build", new { target, commit }, idempotencyKey, a));

		public Task<OrchestratorReply> RequestEditorRestartAsync(ClaimsPrincipal user, string projectId, string reason, string idempotencyKey) =>
			Run(user, ProjectAccess.CanOperate, "Editor-Neustart anfordern", reason,
				a => _client.SubmitJobAsync(projectId, "EditorRestart", new { reason }, idempotencyKey, a));

		public Task<OrchestratorReply> StartClaudeAsync(ClaimsPrincipal user, string projectId, string worktreeId, string idempotencyKey) =>
			Run(user, ProjectAccess.CanMaintain, "Claude starten", $"{projectId}/{worktreeId}",
				a => _client.SubmitJobAsync(projectId, "ClaudeStart", new { worktreeId }, idempotencyKey, a));

		public Task<OrchestratorReply> RequestEditorStartAsync(ClaimsPrincipal user, string projectId, string reason, string key) =>
			Run(user, ProjectAccess.CanOperate, "Editor starten", projectId,
				a => _client.SubmitJobAsync(projectId, "EditorStart", new { reason }, key, a));

		public Task<OrchestratorReply> SubmitPlanAsync(ClaimsPrincipal user, string projectId, string provider, string worktreeId, string plan, string key) =>
			Run(user, ProjectAccess.CanMaintain, "Arbeitsplan übergeben", $"{projectId}/{worktreeId}: {provider}",
				a => _client.SubmitJobAsync(projectId, "AgentPlan", new { provider, worktreeId, plan }, key, a));

		public Task<OrchestratorReply> CancelJobAsync(ClaimsPrincipal user, string jobId) =>
			Run(user, ProjectAccess.CanOperate, "Job abbrechen", jobId, a => _client.CancelJobAsync(jobId, a));

		public Task<OrchestratorReply> ReconcileJobAsync(ClaimsPrincipal user, string jobId, string outcome) =>
			Run(user, ProjectAccess.CanMaintain, "Job klären", $"{jobId} → {outcome}", a => _client.ReconcileJobAsync(jobId, outcome, a));

		public Task<OrchestratorReply> DecideAsync(ClaimsPrincipal user, string approvalId, bool approve) =>
			Run(user, ProjectAccess.CanMaintain, approve ? "Freigabe erteilt" : "Freigabe abgelehnt", approvalId,
				a => _client.DecideApprovalAsync(approvalId, approve, a));

		public Task<OrchestratorReply> RegisterAgentAsync(ClaimsPrincipal user, string projectId, string name, string? worktreeId, string provider) =>
			Run(user, ProjectAccess.CanOperate, "Agent registriert", name, a => _client.RegisterAgentAsync(projectId, name, worktreeId, provider, a));

		public Task<OrchestratorReply> SetRemoteApprovalsAsync(ClaimsPrincipal user, bool enabled) =>
			Run(user, ProjectAccess.CanMaintain, enabled ? "Fernfreigaben eingeschaltet" : "Fernfreigaben ausgeschaltet", "global",
				a => _client.SetRemoteApprovalsAsync(enabled, a));

		public Task<OrchestratorReply> DecidePermissionAsync(ClaimsPrincipal user, PermissionAskDto ask, bool allow) =>
			Run(user, ProjectAccess.CanMaintain, allow ? "Berechtigung erteilt" : "Berechtigung abgelehnt", ask.Summary,
				a => _client.DecidePermissionAsync(ask.Id, allow, a));

		public Task<OrchestratorReply> AcknowledgeAsync(ClaimsPrincipal user, string agentId) =>
			Run(user, ProjectAccess.CanOperate, "Als erledigt markiert", agentId, a => _client.AcknowledgeAgentAsync(agentId, a));

		public Task<OrchestratorReply> RemoveAgentAsync(ClaimsPrincipal user, string agentId) =>
			Run(user, ProjectAccess.CanOperate, "Agent entfernt", agentId, a => _client.RemoveAgentAsync(agentId, a));

		public Task<OrchestratorReply> ResolveReservationAsync(ClaimsPrincipal user, string id, string resolution) =>
			Run(user, ProjectAccess.CanMaintain, "Asset-Reservierung geklärt", $"{id}: {resolution}", a => _client.ResolveReservationAsync(id, resolution, a));

		public Task<OrchestratorReply> ReconcileLeaseAsync(ClaimsPrincipal user, string groupId) =>
			Run(user, ProjectAccess.CanMaintain, "Quarantäne aufgehoben", groupId, a => _client.ReconcileLeaseAsync(groupId, a));

		private async Task<OrchestratorReply> Run(ClaimsPrincipal user, Func<ClaimsPrincipal, bool> allowed, string title, string detail,
			Func<ActorDto, Task<OrchestratorReply>> call) {
			if (!allowed(user))
				return new OrchestratorReply(false, 403, "Keine Berechtigung für diese Aktion.");
			var actor = ProjectAccess.Actor(user);
			var result = await call(actor);
			_log.Add($"Projects: {title}", $"{detail} – {(result.Ok ? "angenommen" : result.Message)} ({actor.UserName})", success: result.Ok);
			if (result.Ok)
				await _projection.RefreshAsync();
			return result;
		}

		private static string Short(string commit) => commit.Length > 10 ? commit[..10] : commit;
	}
}
