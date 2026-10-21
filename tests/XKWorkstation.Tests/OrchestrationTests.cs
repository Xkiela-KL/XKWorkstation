using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using XKWorkstation.Models;
using XKWorkstation.Models.Orchestration;
using XKWorkstation.Services;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Tests {
	/// <summary>Attrappe der Orchestrator-Maschinen-API; zeichnet Anfragen auf.</summary>
	internal sealed class FakeOrchestrator : HttpMessageHandler {
		public Func<HttpRequestMessage, string, HttpResponseMessage>? Respond { get; set; }
		public List<(string Path, string Body)> Requests { get; } = [];

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
			var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
			Requests.Add((request.RequestUri!.AbsolutePath, body));
			if (Respond is null)
				throw new HttpRequestException("connection refused");
			return Respond(request, body);
		}

		public static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
			new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
	}

	public sealed class OrchestrationTests : IDisposable {
		private readonly string _dir = Path.Combine(Path.GetTempPath(), "xkws-orch-" + Guid.NewGuid().ToString("N"));

		public OrchestrationTests() => Directory.CreateDirectory(_dir);

		private sealed class TestEnv(string contentRoot) : Microsoft.Extensions.Hosting.IHostEnvironment {
			public string EnvironmentName { get; set; } = "Test";
			public string ApplicationName { get; set; } = "XKWorkstation.Tests";
			public string ContentRootPath { get; set; } = contentRoot;
			public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
		}

		public void Dispose() {
			try { Directory.Delete(_dir, recursive: true); } catch { /* ignorieren */ }
		}

		private (PowerControlService Power, FakeOrchestrator Fake, ActionLogService Log) CreatePower(bool automaticWhenUnreachable = false) {
			var env = new TestEnv(_dir);
			var settings = new SettingsService(env, NullLogger<SettingsService>.Instance);
			var log = new ActionLogService(settings, NullLogger<ActionLogService>.Instance);
			var fake = new FakeOrchestrator();
			var options = new OrchestratorOptions { Token = "test-token", AutomaticPowerWhenUnreachable = automaticWhenUnreachable };
			var client = new OrchestratorClient(new HttpClient(fake), options, env, NullLogger<OrchestratorClient>.Instance);
			var power = new PowerControlService(settings, new WorkstationState(), log, new WakeOnLanService(),
				new RemoteCommandService(settings, NullLogger<RemoteCommandService>.Instance), new PowerGate(client), options);
			return (power, fake, log);
		}

		private static readonly ActorDto Admin = new("u1", "admin", ["Administrator"]);

		[Fact]
		public async Task BlockedPowerActionIsNotExecutedAndExplainsWhy() {
			var (power, fake, log) = CreatePower();
			fake.Respond = (_, _) => FakeOrchestrator.Json(new { allowed = false, blockers = new[] { "Job Build (Running) in barista-life" } });

			var (outcome, message) = await power.ExecuteAsync(PowerAction.Shutdown, actor: Admin);

			Assert.Equal(ActionOutcome.Blocked, outcome);
			Assert.Contains("Build", message);
			var request = Assert.Single(fake.Requests);
			Assert.Equal("/api/v1/host/maintenance-check", request.Path);
			using var body = JsonDocument.Parse(request.Body);
			Assert.Equal("shutdown", body.RootElement.GetProperty("action").GetString());
			Assert.True(body.RootElement.GetProperty("reserve").GetBoolean());
			Assert.Equal("admin", body.RootElement.GetProperty("actor").GetProperty("userName").GetString());
			Assert.Contains(log.Snapshot(), e => e.Title.Contains("zurückgehalten"));
		}

		[Fact]
		public async Task AutomaticActionNeverOverridesBlock() {
			var (power, fake, _) = CreatePower();
			fake.Respond = (_, _) => FakeOrchestrator.Json(new { allowed = false, blockers = new[] { "Agent arbeitet" } });
			var (outcome, _) = await power.ExecuteAsync(PowerAction.Sleep, "Energiesparplan", actor: null, force: true);
			Assert.Equal(ActionOutcome.Blocked, outcome);
		}

		[Fact]
		public async Task UnreachableOrchestratorHoldsBackAutomaticActionsByDefault() {
			var (power, fake, _) = CreatePower();
			var (outcome, message) = await power.ExecuteAsync(PowerAction.Hibernate, "Timer");
			Assert.Equal(ActionOutcome.Blocked, outcome);
			Assert.Contains("nicht erreichbar", message);
			Assert.Single(fake.Requests);
		}

		[Fact]
		public async Task UnreachableOrchestratorRequiresExplicitConfirmationForManualActions() {
			var (power, _, _) = CreatePower();
			var (outcome, _) = await power.ExecuteAsync(PowerAction.Restart, actor: Admin);
			Assert.Equal(ActionOutcome.Blocked, outcome);
		}

		[Fact]
		public async Task WakeAndLockAreNotGated() {
			var (power, fake, _) = CreatePower();
			Assert.False(PowerGate.IsGated(PowerAction.Wake));
			Assert.False(PowerGate.IsGated(PowerAction.Lock));
			await power.ExecuteAsync(PowerAction.Lock, actor: Admin);
			Assert.Empty(fake.Requests);
		}

		[Theory]
		[InlineData(new[] { "User" }, false, false)]
		[InlineData(new[] { "Operator" }, true, false)]
		[InlineData(new[] { "Administrator" }, true, true)]
		public void ProjectRolesMapToIdentityRoles(string[] roles, bool operate, bool maintain) {
			var identity = new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r))
				.Append(new Claim(ClaimTypes.Name, "u")).Append(new Claim(ClaimTypes.NameIdentifier, "id-1")), "test");
			var user = new ClaimsPrincipal(identity);
			Assert.True(ProjectAccess.CanView(user));
			Assert.Equal(operate, ProjectAccess.CanOperate(user));
			Assert.Equal(maintain, ProjectAccess.CanMaintain(user));
			var actor = ProjectAccess.Actor(user);
			Assert.Equal("id-1", actor.UserId);
			Assert.Equal(roles, actor.Roles);
		}

		[Fact]
		public void AnonymousUserCannotDoAnything() {
			var user = new ClaimsPrincipal(new ClaimsIdentity());
			Assert.False(ProjectAccess.CanView(user));
			Assert.False(ProjectAccess.CanOperate(user));
		}

		[Fact]
		public void ClaudeProjectPathMatchesManagedWorktreeCaseInsensitively() {
			var snapshot = new HostSnapshot {
				Projects = [new ProjectSnapshot {
					Id = "barista-life", RepoRoot = @"X:\Repository\UnrealEngine\BaristaLife",
					Worktrees = [
						new WorktreeDto { Id = "main", Path = @"X:\Repository\UnrealEngine\BaristaLife", IsMain = true },
						new WorktreeDto { Id = "avoidance", Path = @"X:\Repository\UnrealEngine\BaristaLife-wt\avoidance" },
						new WorktreeDto { Id = "gone", Path = @"C:\gone", Missing = true }
					]
				}]
			};
			Assert.Equal(("barista-life", "avoidance"), ClaudeRcService.MatchManaged(snapshot, @"x:/repository/unrealengine/baristalife-wt/AVOIDANCE/"));
			Assert.Equal(("barista-life", "main"), ClaudeRcService.MatchManaged(snapshot, @"X:\Repository\UnrealEngine\BaristaLife"));
			Assert.Null(ClaudeRcService.MatchManaged(snapshot, @"C:\gone"));
			Assert.Null(ClaudeRcService.MatchManaged(null, @"X:\x"));
		}

		[Fact]
		public void SnapshotContractDeserializes() {
			const string json = """
				{"schemaVersion":1,"hostId":"workstation","epoch":3,"sequence":42,"generatedAtUtc":"2026-10-21T08:00:00Z",
				 "orchestratorVersion":"1.0.0","startedAtUtc":"2026-10-21T07:00:00Z","tunnelState":"Connected","hostLeases":[],
				 "projects":[{"id":"barista-life","name":"Barista Life","kind":"unreal","repoRoot":"X:\\R","branch":"main","head":"abc",
				   "worktrees":[{"id":"main","path":"X:\\R","branch":"main","head":"abc","isMain":true,"locked":false,"missing":false}],
				   "editor":{"projectId":"barista-life","state":"Running","pid":52180,"monolithHealthy":true,"unrealMcpListening":true,
				     "dirtyKnown":true,"dirtyPackages":[],"headlessProcesses":0,"checkedUtc":"2026-10-21T08:00:00Z","stateVersion":"x","epoch":"52180:1"},
				   "agents":[{"id":"claude-code:s1","provider":"claude-code","sessionId":"s1","name":"Barista Life · s1","state":"Working",
				     "firstSeenUtc":"2026-10-21T07:59:00Z","manual":false,"futureField":123}],
				   "jobs":[{"id":"job_1","projectId":"barista-life","type":"Build","state":"Queued","createdUtc":"2026-10-21T08:00:00Z",
				     "updatedUtc":"2026-10-21T08:00:00Z","actor":"admin","params":{"target":"Editor","commit":"0123456789"},"version":2}],
				   "approvals":[],"leases":[],"reservations":[],"buildTargets":["Editor"],
				   "capabilities":{"claudeStart":true,"build":true,"editorRestart":true,"observation":true,"coordination":true,"autonomousResume":false}}],
				 "remoteApprovalsEnabled":true,"pendingPermissions":[{"id":"perm_1","sessionId":"claude-code:s1","projectId":"barista-life",
				   "tool":"Bash","summary":"Bash: git push","createdUtc":"2026-10-21T08:00:00Z","expiresUtc":"2026-10-21T08:10:00Z","state":"Pending"}]}
				""";
			var s = JsonSerializer.Deserialize<HostSnapshot>(json, OrchestratorClient.JsonOptions)!;
			var p = Assert.Single(s.Projects);
			Assert.True(p.IsUnreal);
			Assert.Equal("Running", p.Editor!.State);
			Assert.Equal("Working", p.Agents[0].State);
			Assert.Equal("Editor", p.Jobs[0].Param("target"));
			Assert.True(p.Jobs[0].IsActive);
			Assert.False(p.Capabilities.AutonomousResume);
			Assert.True(s.RemoteApprovalsEnabled);
			Assert.Equal("Bash: git push", Assert.Single(s.PendingPermissions).Summary);
		}

		[Fact]
		public void FingerprintIgnoresTimestampButSeesPendingPermissions() {
			var a = new HostSnapshot { Sequence = 5, GeneratedAtUtc = DateTimeOffset.UtcNow };
			var b = new HostSnapshot { Sequence = 5, GeneratedAtUtc = DateTimeOffset.UtcNow.AddSeconds(3) };
			Assert.Equal(OrchestratorProjection.Fingerprint(a), OrchestratorProjection.Fingerprint(b));
			b.PendingPermissions.Add(new PermissionAskDto { Id = "perm_1" });
			Assert.NotEqual(OrchestratorProjection.Fingerprint(a), OrchestratorProjection.Fingerprint(b));
			Assert.NotEqual(default, b.GeneratedAtUtc);
		}

		[Fact]
		public async Task ClientWithoutTokenIsDisabledAndNeverCallsOut() {
			var env = new TestEnv(_dir);
			var fake = new FakeOrchestrator();
			var client = new OrchestratorClient(new HttpClient(fake), new OrchestratorOptions { TokenFile = "data/missing.token" }, env, NullLogger<OrchestratorClient>.Instance);
			Assert.False(client.Configured);
			Assert.Null(await client.GetSnapshotAsync(CancellationToken.None));
			var r = await client.SubmitJobAsync("p", "Build", new { }, "k", Admin);
			Assert.False(r.Ok);
			Assert.Empty(fake.Requests);
		}

		[Fact]
		public async Task CommandErrorsAreMappedToMessages() {
			var env = new TestEnv(_dir);
			var fake = new FakeOrchestrator { Respond = (_, _) => FakeOrchestrator.Json(new { error = "Rolle Operator erforderlich." }, HttpStatusCode.Forbidden) };
			var client = new OrchestratorClient(new HttpClient(fake), new OrchestratorOptions { Token = "t" }, env, NullLogger<OrchestratorClient>.Instance);
			var r = await client.SubmitJobAsync("p", "Build", new { target = "Editor" }, "k", Admin);
			Assert.False(r.Ok);
			Assert.Equal(403, r.Status);
			Assert.Equal("Rolle Operator erforderlich.", r.Message);
		}
	}
}
