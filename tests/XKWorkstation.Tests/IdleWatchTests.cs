using System.Net;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using XKWorkstation.Models;
using XKWorkstation.Models.Orchestration;
using XKWorkstation.Services;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Tests {
	public sealed class IdleWatchTests : IDisposable {
		private readonly string _dir = Path.Combine(Path.GetTempPath(), "xkws-idle-" + Guid.NewGuid().ToString("N"));

		public IdleWatchTests() => Directory.CreateDirectory(_dir);

		public void Dispose() {
			try { Directory.Delete(_dir, recursive: true); } catch { /* ignorieren */ }
		}

		private sealed class Env(string root) : IHostEnvironment {
			public string EnvironmentName { get; set; } = "Test";
			public string ApplicationName { get; set; } = "t";
			public string ContentRootPath { get; set; } = root;
			public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
		}

		private static HostSnapshot Snapshot(params AgentDto[] agents) => new() {
			Projects = [new ProjectSnapshot { Id = "bl", Name = "Barista Life", Agents = [.. agents] }]
		};

		private (IdleWatchService Idle, Func<HostSnapshot, Task> SetSnapshot, WorkstationState State) Create() {
			var env = new Env(_dir);
			var settings = new SettingsService(env, NullLogger<SettingsService>.Instance);
			var log = new ActionLogService(settings, NullLogger<ActionLogService>.Instance);
			HostSnapshot current = Snapshot();
			var fake = new FakeOrchestrator { Respond = (req, _) => FakeOrchestrator.Json(current) };
			var options = new OrchestratorOptions { Token = "t" };
			var client = new OrchestratorClient(new HttpClient(fake), options, env, NullLogger<OrchestratorClient>.Instance);
			var projection = new OrchestratorProjection(client, options, NullLogger<OrchestratorProjection>.Instance);
			var state = new WorkstationState();
			var power = new PowerControlService(settings, state, log, new WakeOnLanService(), new RemoteCommandService(settings, NullLogger<RemoteCommandService>.Instance), new PowerGate(client), options);
			var idle = new IdleWatchService(projection, power, state, log, env);
			return (idle, async s => { current = s; await projection.RefreshAsync(); }, state);
		}

		[Fact]
		public void WorkingSilentAndJobsAreBusyWaitingIsNot() {
			var snap = Snapshot(
				new AgentDto { Name = "a", State = "Working" },
				new AgentDto { Name = "b", State = "Silent" },
				new AgentDto { Name = "c", State = "Waiting", WaitKind = "Question" },
				new AgentDto { Name = "d", State = "Working", WaitKind = "Permission" },
				new AgentDto { Name = "e", State = "Ended" });
			snap.Projects[0].Jobs.Add(new JobDto { Type = "Build", State = "Running" });
			snap.Projects[0].Jobs.Add(new JobDto { Type = "EditorRestart", State = "AwaitingApproval" });
			var busy = IdleWatchService.FindBusy(snap)!;
			Assert.Equal(3, busy.Count);
			Assert.Contains(busy, b => b.What.StartsWith("a "));
			Assert.Contains(busy, b => b.What.Contains("still"));
			Assert.Contains(busy, b => b.What.Contains("Build"));
			Assert.Null(IdleWatchService.FindBusy(null));
		}

		[Fact]
		public async Task CountsDownOnlyWhileEveryoneWaitsAndRestartsWhenSomeoneWorks() {
			var (idle, set, state) = Create();
			state.SetStatus(true, 1);
			await set(Snapshot(new AgentDto { Name = "a", State = "Working" }));
			idle.Arm(PowerAction.Sleep, 5, "admin");
			var t0 = DateTimeOffset.UtcNow;
			Assert.False(idle.Evaluate(t0));
			Assert.Equal(IdleStatus.Busy, idle.Status);

			await set(Snapshot(new AgentDto { Name = "a", State = "Waiting" }));
			Assert.False(idle.Evaluate(t0.AddMinutes(1)));
			Assert.Equal(IdleStatus.Counting, idle.Status);
			Assert.False(idle.Evaluate(t0.AddMinutes(4)));

			// Jemand arbeitet wieder: Countdown beginnt neu.
			await set(Snapshot(new AgentDto { Name = "a", State = "Working" }));
			Assert.False(idle.Evaluate(t0.AddMinutes(5)));
			await set(Snapshot(new AgentDto { Name = "a", State = "Waiting" }));
			Assert.False(idle.Evaluate(t0.AddMinutes(6)));
			Assert.False(idle.Evaluate(t0.AddMinutes(10)));
			Assert.True(idle.Evaluate(t0.AddMinutes(11)));
		}

		[Fact]
		public async Task NothingHappensWithoutOrchestratorOrWhenDisarmed() {
			var (idle, set, state) = Create();
			state.SetStatus(true, 1);
			Assert.False(idle.Evaluate(DateTimeOffset.UtcNow));
			Assert.Equal(IdleStatus.Off, idle.Status);
			idle.Arm(PowerAction.Shutdown, 0, "admin");
			// Projektion hat noch keine Daten → unbekannt, nie auslösen.
			Assert.False(idle.Evaluate(DateTimeOffset.UtcNow));
			Assert.Equal(IdleStatus.Unknown, idle.Status);
			await set(Snapshot());
			Assert.True(idle.Evaluate(DateTimeOffset.UtcNow));
			idle.Disarm("admin");
			Assert.False(idle.Evaluate(DateTimeOffset.UtcNow));
		}

		[Fact]
		public async Task ArmedStateSurvivesRestartAndOfflinePcDisarms() {
			var (idle, set, state) = Create();
			idle.Arm(PowerAction.Hibernate, 10, "admin");
			var (again, _, state2) = Create();
			Assert.True(again.Current.Armed);
			Assert.Equal(PowerAction.Hibernate, again.Current.Action);
			state2.SetStatus(false, null);
			Assert.False(again.Evaluate(DateTimeOffset.UtcNow));
			Assert.False(again.Current.Armed);
			await Task.CompletedTask;
		}
	}
}
