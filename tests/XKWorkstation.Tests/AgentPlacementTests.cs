using XKWorkstation.Models.Orchestration;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Tests {
	public sealed class AgentPlacementTests {
		private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

		private static AgentDto Agent(string sid, string wt, string state = "Working", string? activity = null, string? detail = null, int ageMinutes = 1) => new() {
			Id = $"claude-code:{sid}", SessionId = sid, Provider = "claude-code", WorktreeId = wt, Name = $"{wt} · {sid}", State = state,
			Activity = activity, ActivityDetail = detail, ActivityUtc = activity is null ? null : Now.AddMinutes(-ageMinutes), LastEventUtc = Now
		};

		private static LeaseDto Lease(string owner, string resource, string state = "Granted", string ownerKind = "ToolCall", string purpose = "p") =>
			new() { Id = Guid.NewGuid().ToString(), GroupId = Guid.NewGuid().ToString(), OwnerId = owner, Resource = resource, State = state, OwnerKind = ownerKind, Purpose = purpose, RequestedUtc = Now.AddMinutes(-2) };

		private static AgentMapModel Map(ProjectSnapshot p) => AgentPlacement.Compute(p, [], Now);

		[Fact]
		public void PlacesAgentsByWorkArea() {
			var p = new ProjectSnapshot {
				Id = "bl",
				Agents = [
					Agent("a", "ui-demo", activity: "Editor", detail: "BP_Train"),
					Agent("b", "footsteps", activity: "Cpp", detail: "Footsteps.cpp"),
					Agent("c", "main", state: "Waiting"),
					Agent("d", "stacking", activity: "Cpp", ageMinutes: 30),
					Agent("e", "phone", state: "Silent"),
					Agent("x", "old", state: "Ended")
				]
			};
			var m = Map(p);
			Assert.Equal(5, m.Agents.Count);
			Assert.Equal(AgentZone.Editor, m.Agents.Single(a => a.Label == "ui-demo").Zone);
			Assert.Equal("BP_Train", m.Agents.Single(a => a.Label == "ui-demo").Detail);
			Assert.Equal(AgentZone.Cpp, m.Agents.Single(a => a.Label == "footsteps").Zone);
			Assert.Equal(AgentZone.AwaitsFinish, m.Agents.Single(a => a.Label == "main").Zone);
			Assert.Equal(AgentZone.Other, m.Agents.Single(a => a.Label == "stacking").Zone); // Bereich veraltet
			Assert.Equal(AgentZone.Unclear, m.Agents.Single(a => a.Label == "phone").Zone);
			Assert.Equal(1, m.EndedRecently);
		}

		[Fact]
		public void WaitingForBuildNamesTheBlockingJob() {
			var p = new ProjectSnapshot {
				Id = "bl",
				Agents = [Agent("a", "footsteps", activity: "Build")],
				Leases = [
					Lease("claude-code:a|t1", "host/workstation/cpp-build", "Queued"),
					Lease("job_1", "host/workstation/cpp-build", "Granted", "Job", "Build job_1")
				],
				Jobs = [new JobDto { Id = "job_1", Type = "Build", State = "Running", Params = System.Text.Json.JsonDocument.Parse("""{"target":"Editor","commit":"0123456789abcdef"}""").RootElement }]
			};
			var m = Map(p);
			var a = Assert.Single(m.Agents);
			Assert.Equal(AgentZone.WaitBuild, a.Zone);
			Assert.Equal("wegen Build-Job", a.Detail);
			Assert.NotNull(m.RunningBuild);
		}

		[Fact]
		public void AgentHoldingEditorDuringWaitingRestartIsFlagged() {
			var p = new ProjectSnapshot {
				Id = "bl",
				Agents = [Agent("a", "ui-demo", activity: "Editor", detail: "L_Demo"), Agent("b", "boss-key", activity: "Editor")],
				Leases = [
					Lease("claude-code:a|t1", "editor/bl/lifecycle"), Lease("claude-code:a|t1", "editor/bl/mcp"),
					Lease("claude-code:b|t9", "editor/bl/mcp", "Queued"),
					Lease("job_r", "editor/bl/lifecycle", "Queued", "Job", "EditorRestart job_r")
				],
				Jobs = [new JobDto { Id = "job_r", Type = "EditorRestart", State = "Queued" }]
			};
			var m = Map(p);
			var holder = m.Agents.Single(a => a.Label == "ui-demo");
			Assert.True(holder.BlocksRestart);
			Assert.Equal(AgentZone.Editor, holder.Zone);
			Assert.Equal(AgentZone.WaitEditor, m.Agents.Single(a => a.Label == "boss-key").Zone);
			Assert.Equal(["ui-demo"], m.Restart!.BlockedBy.Select(b => b.Label));
		}

		[Theory]
		[InlineData("Waiting", "Question", AgentZone.NeedsYou)]
		[InlineData("Waiting", "Problem", AgentZone.NeedsYou)]
		[InlineData("Working", "Permission", AgentZone.NeedsYou)]
		[InlineData("Waiting", "Test", AgentZone.AwaitsFinish)]
		[InlineData("Waiting", "Review", AgentZone.AwaitsFinish)]
		[InlineData("Waiting", null, AgentZone.AwaitsFinish)]
		public void WaitKindDecidesRedOrBlue(string state, string? kind, AgentZone expected) {
			var a = Agent("a", "ui-demo", state: state);
			a.WaitKind = kind;
			Assert.Equal(expected, Map(new ProjectSnapshot { Id = "bl", Agents = [a] }).Agents.Single().Zone);
		}

		[Fact]
		public void RecentCrashNeedsYouOldCrashIsHidden() {
			var recent = Agent("a", "ui-demo", state: "Crashed"); recent.EndedUtc = Now.AddMinutes(-10);
			var old = Agent("b", "old", state: "Crashed"); old.EndedUtc = Now.AddHours(-3);
			var m = Map(new ProjectSnapshot { Id = "bl", Agents = [recent, old] });
			Assert.Equal(AgentZone.NeedsYou, Assert.Single(m.Agents).Zone);
		}

		[Fact]
		public void AcknowledgedOrSeenFinishedAgentsRest() {
			var acked = Agent("a", "wt-a", state: "Waiting"); acked.WaitKind = "Test"; acked.WaitUtc = Now.AddMinutes(-20); acked.AckUtc = Now.AddMinutes(-5);
			var seen = Agent("b", "wt-b", state: "Waiting"); seen.WaitKind = "Review"; seen.WaitUtc = Now.AddMinutes(-20); seen.SeenUtc = Now.AddMinutes(-2);
			var seenTest = Agent("c", "wt-c", state: "Waiting"); seenTest.WaitKind = "Test"; seenTest.WaitUtc = Now.AddMinutes(-20); seenTest.SeenUtc = Now.AddMinutes(-2);
			var newRound = Agent("d", "wt-d", state: "Waiting"); newRound.WaitKind = "Review"; newRound.AckUtc = Now.AddMinutes(-30); newRound.WaitUtc = Now.AddMinutes(-1);
			var m = Map(new ProjectSnapshot { Id = "bl", Agents = [acked, seen, seenTest, newRound] });
			Assert.Equal(AgentZone.Resting, m.Agents.Single(a => a.Label == "wt-a").Zone);
			Assert.Equal(AgentZone.Resting, m.Agents.Single(a => a.Label == "wt-b").Zone);
			Assert.Equal(AgentZone.AwaitsFinish, m.Agents.Single(a => a.Label == "wt-c").Zone);
			Assert.Equal(AgentZone.AwaitsFinish, m.Agents.Single(a => a.Label == "wt-d").Zone);
		}
		[Fact]
		public void TwoSessionsInSameWorktreeGetDistinctLabels() {
			var p = new ProjectSnapshot { Id = "bl", Agents = [Agent("aaaa1111", "main"), Agent("bbbb2222", "main")] };
			var labels = Map(p).Agents.Select(a => a.Label).ToList();
			Assert.Equal(2, labels.Distinct().Count());
		}
	}
}
