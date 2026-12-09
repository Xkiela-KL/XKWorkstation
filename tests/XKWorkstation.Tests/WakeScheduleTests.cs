using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using XKWorkstation.Models;
using XKWorkstation.Models.Orchestration;
using XKWorkstation.Services;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Tests {
	public sealed class WakeScheduleTests : IDisposable {
		private readonly string _dir = Path.Combine(Path.GetTempPath(), "xkws-wake-" + Guid.NewGuid().ToString("N"));

		public WakeScheduleTests() => Directory.CreateDirectory(_dir);

		public void Dispose() {
			try { Directory.Delete(_dir, recursive: true); } catch { /* ignorieren */ }
		}

		private sealed class Env(string root) : IHostEnvironment {
			public string EnvironmentName { get; set; } = "Test";
			public string ApplicationName { get; set; } = "t";
			public string ContentRootPath { get; set; } = root;
			public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
		}

		private sealed record Rig(WakeScheduleService Schedule, IdleWatchService Idle, WorkstationState State, Func<HostSnapshot?, Task> SetSnapshot);

		/// <summary>Ohne MAC-Adresse geht kein echtes Magic Packet ins Netz – der Versuch wird nur gezählt.</summary>
		private Rig Create() {
			var env = new Env(_dir);
			var settings = new SettingsService(env, NullLogger<SettingsService>.Instance);
			var log = new ActionLogService(settings, NullLogger<ActionLogService>.Instance);
			HostSnapshot? current = null;
			var fake = new FakeOrchestrator {
				Respond = (_, _) => current is null ? new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable) : FakeOrchestrator.Json(current)
			};
			var options = new OrchestratorOptions { Token = "t" };
			var client = new OrchestratorClient(new HttpClient(fake), options, env, NullLogger<OrchestratorClient>.Instance);
			var projection = new OrchestratorProjection(client, options, NullLogger<OrchestratorProjection>.Instance);
			var state = new WorkstationState();
			var power = new PowerControlService(settings, state, log, new WakeOnLanService(), new RemoteCommandService(settings, NullLogger<RemoteCommandService>.Instance), new PowerGate(client), options);
			var idle = new IdleWatchService(projection, power, state, log, env);
			var schedule = new WakeScheduleService(power, state, idle, log, env);
			return new Rig(schedule, idle, state, async s => { current = s; await projection.RefreshAsync(); });
		}

		[Fact]
		public void RejectsPastAndFarFutureTimes() {
			var r = Create();
			var now = DateTimeOffset.UtcNow;
			Assert.Throws<ArgumentException>(() => r.Schedule.Add(now.AddMinutes(-1), null, 5, 15, "admin", now));
			Assert.Throws<ArgumentException>(() => r.Schedule.Add(now.AddDays(31), null, 5, 15, "admin", now));
			Assert.ThrowsAny<ArgumentException>(() => r.Schedule.Add(now.AddHours(1), PowerAction.Restart, 5, 15, "admin", now));
		}

		[Fact]
		public async Task WakesRetriesAndArmsIdleWatchOnceOnline() {
			var r = Create();
			r.State.SetStatus(false, null);
			var now = DateTimeOffset.UtcNow;
			var w = r.Schedule.Add(now.AddHours(1), PowerAction.Hibernate, 5, 15, "admin", now);

			await r.Schedule.ProcessAsync(now.AddMinutes(30));
			Assert.Equal(ScheduledWakeState.Pending, r.Schedule.Items.Single().State);

			var due = now.AddHours(1);
			await r.Schedule.ProcessAsync(due);
			var item = r.Schedule.Items.Single();
			Assert.Equal(ScheduledWakeState.Waking, item.State);
			Assert.Equal(1, item.Packets);

			// Innerhalb des Intervalls kein weiteres Paket, danach schon.
			await r.Schedule.ProcessAsync(due.AddMinutes(1));
			Assert.Equal(1, r.Schedule.Items.Single().Packets);
			await r.Schedule.ProcessAsync(due.AddMinutes(2));
			Assert.Equal(2, r.Schedule.Items.Single().Packets);

			r.State.SetStatus(true, 1);
			await r.Schedule.ProcessAsync(due.AddMinutes(3));
			item = r.Schedule.Items.Single();
			Assert.Equal(ScheduledWakeState.Done, item.State);
			var idle = r.Idle.Current;
			Assert.True(idle.Armed);
			Assert.Equal(PowerAction.Hibernate, idle.Action);
			Assert.True(idle.AllowWithoutOrchestrator);
			Assert.Equal(due.AddMinutes(18), idle.NotBefore);
			Assert.Equal(w.Id, item.Id);
		}

		[Fact]
		public async Task AlreadyOnlineAndStayOnDoesNotArm() {
			var r = Create();
			r.State.SetStatus(true, 1);
			var now = DateTimeOffset.UtcNow;
			r.Schedule.Add(now.AddMinutes(5), null, 5, 15, "admin", now);
			await r.Schedule.ProcessAsync(now.AddMinutes(5));
			var item = r.Schedule.Items.Single();
			Assert.Equal(ScheduledWakeState.Done, item.State);
			Assert.Equal(0, item.Packets);
			Assert.StartsWith("War bereits an", item.Message);
			Assert.False(r.Idle.Current.Armed);
		}

		[Fact]
		public async Task MissedWhenTooLateAndFailedAfterTimeout() {
			var r = Create();
			r.State.SetStatus(false, null);
			var now = DateTimeOffset.UtcNow;
			var late = r.Schedule.Add(now.AddMinutes(1), null, 5, 15, "admin", now);
			var dead = r.Schedule.Add(now.AddHours(2), null, 5, 15, "admin", now);

			await r.Schedule.ProcessAsync(now.AddMinutes(1) + WakeScheduleService.CatchUpWindow + TimeSpan.FromMinutes(1));
			Assert.Equal(ScheduledWakeState.Missed, r.Schedule.Items.Single(i => i.Id == late.Id).State);

			await r.Schedule.ProcessAsync(now.AddHours(2));
			await r.Schedule.ProcessAsync(now.AddHours(2) + WakeScheduleService.WakeTimeout);
			Assert.Equal(ScheduledWakeState.Failed, r.Schedule.Items.Single(i => i.Id == dead.Id).State);
		}

		[Fact]
		public void ScheduleSurvivesRestartAndCanBeCancelled() {
			var r = Create();
			var now = DateTimeOffset.UtcNow;
			var w = r.Schedule.Add(now.AddHours(3), PowerAction.Sleep, 10, 30, "admin", now);
			var again = Create();
			var loaded = again.Schedule.Items.Single();
			Assert.Equal(w.At, loaded.At);
			Assert.Equal(PowerAction.Sleep, loaded.Then);
			Assert.True(again.Schedule.Cancel(w.Id, "admin"));
			Assert.False(again.Schedule.Cancel(w.Id, "admin"));
			Assert.Equal(ScheduledWakeState.Cancelled, again.Schedule.Items.Single().State);
		}

		[Fact]
		public async Task IdleWatchHoldsUntilMinimumUptime() {
			var r = Create();
			r.State.SetStatus(true, 1);
			await r.SetSnapshot(new HostSnapshot { Projects = [new ProjectSnapshot { Id = "p", Name = "P" }] });
			var t0 = DateTimeOffset.UtcNow;
			r.Idle.Arm(PowerAction.Sleep, 0, "admin", notBefore: t0.AddMinutes(15));
			Assert.False(r.Idle.Evaluate(t0));
			Assert.Equal(IdleStatus.Holding, r.Idle.Status);
			Assert.False(r.Idle.Evaluate(t0.AddMinutes(14)));
			Assert.True(r.Idle.Evaluate(t0.AddMinutes(15)));
		}

		[Fact]
		public void FallbackWithoutOrchestratorOnlyWhenAllowedAndAfterDelay() {
			var r = Create();
			r.State.SetStatus(true, 1);
			var t0 = DateTimeOffset.UtcNow;
			r.Idle.Arm(PowerAction.Hibernate, 5, "admin");
			r.Idle.Evaluate(t0);
			Assert.Equal(IdleStatus.Unknown, r.Idle.Status);
			r.Idle.Evaluate(t0.AddMinutes(30));
			Assert.False(r.Idle.ShouldTryWithoutOrchestrator(t0.AddMinutes(30)));

			r.Idle.Arm(PowerAction.Hibernate, 5, "admin", allowWithoutOrchestrator: true);
			r.Idle.Evaluate(t0);
			Assert.False(r.Idle.ShouldTryWithoutOrchestrator(t0.AddMinutes(9)));
			// Arm() beginnt mit der echten Uhrzeit (minimal nach t0) zu zählen.
			r.Idle.Evaluate(t0.AddMinutes(11));
			Assert.True(r.Idle.ShouldTryWithoutOrchestrator(t0.AddMinutes(11)));
		}
	}
}
