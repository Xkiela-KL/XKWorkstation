using System.Text.Json;

namespace XKWorkstation.Models.Orchestration {
	// Spiegel des XKOrchestrator-Snapshots (Schema 1). Enums bleiben Strings, damit neue Werte
	// des Windows-Dienstes die Anzeige nicht brechen.

	public sealed class HostSnapshot {
		public int SchemaVersion { get; set; }
		public string HostId { get; set; } = "";
		public long Epoch { get; set; }
		public long Sequence { get; set; }
		public DateTimeOffset GeneratedAtUtc { get; set; }
		public string OrchestratorVersion { get; set; } = "";
		public DateTimeOffset StartedAtUtc { get; set; }
		public string TunnelState { get; set; } = "";
		public List<LeaseDto> HostLeases { get; set; } = [];
		public List<ProjectSnapshot> Projects { get; set; } = [];
		public bool RemoteApprovalsEnabled { get; set; }
		public List<PermissionAskDto> PendingPermissions { get; set; } = [];
	}

	public sealed class PermissionAskDto {
		public string Id { get; set; } = "";
		public string SessionId { get; set; } = "";
		public string? ProjectId { get; set; }
		public string Tool { get; set; } = "";
		public string Summary { get; set; } = "";
		public DateTimeOffset CreatedUtc { get; set; }
		public DateTimeOffset ExpiresUtc { get; set; }
	}

	public sealed class ProjectSnapshot {
		public string Id { get; set; } = "";
		public string Name { get; set; } = "";
		public string Kind { get; set; } = "";
		public string RepoRoot { get; set; } = "";
		public string? Branch { get; set; }
		public string? Head { get; set; }
		public DateTimeOffset? RepoScannedUtc { get; set; }
		public string? RepoError { get; set; }
		public List<WorktreeDto> Worktrees { get; set; } = [];
		public EditorDto? Editor { get; set; }
		public FileLocksDto? FileLocks { get; set; }
		public List<AgentDto> Agents { get; set; } = [];
		public List<JobDto> Jobs { get; set; } = [];
		public List<ApprovalDto> Approvals { get; set; } = [];
		public List<LeaseDto> Leases { get; set; } = [];
		public List<ReservationDto> Reservations { get; set; } = [];
		public List<string> BuildTargets { get; set; } = [];
		public CapabilitiesDto Capabilities { get; set; } = new();
		public ProjectGitDto? Git { get; set; }
		public string? IssueUrlTemplate { get; set; }
		public string? MainBranch { get; set; }

		public bool IsUnreal => Kind.Equals("unreal", StringComparison.OrdinalIgnoreCase);
	}

	public sealed class ProjectGitDto {
		public List<WorktreeGitDto> Worktrees { get; set; } = [];
		public List<FileOverlapDto> Overlaps { get; set; } = [];
		public DateTimeOffset ScannedUtc { get; set; }
	}

	public sealed class WorktreeGitDto {
		public string WorktreeId { get; set; } = "";
		public string? Branch { get; set; }
		public int AheadMain { get; set; }
		public int BehindMain { get; set; }
		public bool HasUpstream { get; set; }
		public int AheadUpstream { get; set; }
		public int BehindUpstream { get; set; }
		public List<GitChangeDto> Changes { get; set; } = [];
		public int Insertions { get; set; }
		public int Deletions { get; set; }
		public List<GitCommitDto> Commits { get; set; } = [];
		public int BranchFileCount { get; set; }
		public string? Error { get; set; }

		public int Count(string category) => Changes.Count(c => c.Category == category);
		public bool HasActivity => Changes.Count > 0 || AheadMain > 0 || AheadUpstream > 0;
	}

	public sealed class GitChangeDto {
		public string Path { get; set; } = "";
		public string Status { get; set; } = "";
		public string Category { get; set; } = "";
	}

	public sealed class GitCommitDto {
		public string Sha { get; set; } = "";
		public string Subject { get; set; } = "";
		public string Author { get; set; } = "";
		public DateTimeOffset When { get; set; }
	}

	public sealed class FileOverlapDto {
		public string Path { get; set; } = "";
		public string Category { get; set; } = "";
		public List<string> Worktrees { get; set; } = [];
		public bool Uncommitted { get; set; }
		public string Severity { get; set; } = "";
	}

	public sealed class CapabilitiesDto {
		public bool ClaudeStart { get; set; }
		public bool Build { get; set; }
		public bool EditorRestart { get; set; }
		public bool Observation { get; set; }
		public bool Coordination { get; set; }
		public bool AutonomousResume { get; set; }
		public bool ThreadRead { get; set; }
		public bool EditorStart { get; set; }
		public List<string> PlanProviders { get; set; } = [];
	}

	public sealed class WorktreeDto {
		public string Id { get; set; } = "";
		public string Path { get; set; } = "";
		public string? Branch { get; set; }
		public string? Head { get; set; }
		public bool IsMain { get; set; }
		public bool Locked { get; set; }
		public string? LockReason { get; set; }
		public bool Missing { get; set; }
	}

	public sealed class EditorDto {
		public string State { get; set; } = "Unknown";
		public int? Pid { get; set; }
		public DateTimeOffset? StartedUtc { get; set; }
		public bool MonolithHealthy { get; set; }
		public bool UnrealMcpListening { get; set; }
		public bool DirtyKnown { get; set; }
		public List<string> DirtyPackages { get; set; } = [];
		public int HeadlessProcesses { get; set; }
		public DateTimeOffset CheckedUtc { get; set; }
		public string? Detail { get; set; }
	}

	public sealed class FileLocksDto {
		public List<FileLockDto> Locks { get; set; } = [];
		public List<string> Queue { get; set; } = [];
		public string? Error { get; set; }
	}

	public sealed class FileLockDto {
		public string Name { get; set; } = "";
		public string Holder { get; set; } = "";
		public string? Purpose { get; set; }
		public string? Since { get; set; }
	}

	public sealed class AgentDto {
		public string Id { get; set; } = "";
		public string Provider { get; set; } = "";
		public string SessionId { get; set; } = "";
		public string? ProjectId { get; set; }
		public string? WorktreeId { get; set; }
		public string? Cwd { get; set; }
		public string Name { get; set; } = "";
		public string State { get; set; } = "";
		public DateTimeOffset FirstSeenUtc { get; set; }
		public DateTimeOffset? LastEventUtc { get; set; }
		public string? LastEvent { get; set; }
		public string? CurrentTool { get; set; }
		public int? Pid { get; set; }
		public bool Manual { get; set; }
		public DateTimeOffset? EndedUtc { get; set; }
		public string? EndReason { get; set; }
		public string? PermissionMode { get; set; }
		public string? Activity { get; set; }
		public string? ActivityDetail { get; set; }
		public DateTimeOffset? ActivityUtc { get; set; }
		public string? Topic { get; set; }
		public string? WaitKind { get; set; }
		public string? WaitSummary { get; set; }
		public DateTimeOffset? WaitUtc { get; set; }
		public string? StatusText { get; set; }
		public DateTimeOffset? StatusUtc { get; set; }
		public string? Model { get; set; }
		public string? Effort { get; set; }
		public int? Turns { get; set; }
		public string? AppStatus { get; set; }
		public string? AppCategory { get; set; }
		public DateTimeOffset? AckUtc { get; set; }
		public DateTimeOffset? SeenUtc { get; set; }
	}

	public sealed class JobDto {
		public string Id { get; set; } = "";
		public string ProjectId { get; set; } = "";
		public string Type { get; set; } = "";
		public string State { get; set; } = "";
		public string? StateReason { get; set; }
		public DateTimeOffset CreatedUtc { get; set; }
		public DateTimeOffset UpdatedUtc { get; set; }
		public string Actor { get; set; } = "";
		public JsonElement Params { get; set; }
		public JsonElement? Result { get; set; }
		public string? ApprovalId { get; set; }

		public bool IsTerminal => State is "Succeeded" or "Rejected" or "Failed" or "Cancelled";
		public bool IsActive => !IsTerminal;
		public string? Param(string key) =>
			Params.ValueKind == JsonValueKind.Object && Params.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
	}

	public sealed class ApprovalDto {
		public string Id { get; set; } = "";
		public string JobId { get; set; } = "";
		public string Summary { get; set; } = "";
		public DateTimeOffset CreatedUtc { get; set; }
		public DateTimeOffset ExpiresUtc { get; set; }
		public string State { get; set; } = "";
		public List<string> Consequences { get; set; } = [];
	}

	public sealed class LeaseDto {
		public string Id { get; set; } = "";
		public string GroupId { get; set; } = "";
		public string Resource { get; set; } = "";
		public string Mode { get; set; } = "";
		public string OwnerKind { get; set; } = "";
		public string OwnerId { get; set; } = "";
		public string Purpose { get; set; } = "";
		public string State { get; set; } = "";
		public long Fence { get; set; }
		public DateTimeOffset RequestedUtc { get; set; }
		public DateTimeOffset? GrantedUtc { get; set; }
		public DateTimeOffset? ExpiresUtc { get; set; }
	}

	public sealed class ReservationDto {
		public string Id { get; set; } = "";
		public string Asset { get; set; } = "";
		public string HolderId { get; set; } = "";
		public string HolderLabel { get; set; } = "";
		public string Source { get; set; } = "";
		public string State { get; set; } = "";
		public DateTimeOffset CreatedUtc { get; set; }
		public DateTimeOffset UpdatedUtc { get; set; }
		public string? Note { get; set; }
	}

	public sealed class EventDto {
		public long Sequence { get; set; }
		public string Type { get; set; } = "";
		public string? AggregateId { get; set; }
		public DateTimeOffset OccurredUtc { get; set; }
		public JsonElement Payload { get; set; }

		public string? P(string key) =>
			Payload.ValueKind == JsonValueKind.Object && Payload.TryGetProperty(key, out var v)
				? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()
				: null;
	}

	public sealed class JobDetailDto {
		public JobDto Job { get; set; } = new();
		public List<string> Log { get; set; } = [];
		public List<string> BuildLog { get; set; } = [];
	}

	public sealed class MaintenanceCheckDto {
		public bool Allowed { get; set; }
		public List<string> Blockers { get; set; } = [];
		public string? ReservationGroup { get; set; }
	}

	/// <summary>Übermittelte Identität des angemeldeten Benutzers (vom Pi authentifiziert).</summary>
	public sealed record ActorDto(string UserId, string UserName, IReadOnlyList<string> Roles);

	public enum OrchestratorConnection { Disabled, Unknown, Connected, Stale, Offline }

	public sealed record OrchestratorReply(bool Ok, int Status, string Message, string? JobId = null);
}
