using System.Text.Json;
using XKStandby.Core;

namespace XKWorkstation.Tests {
	public sealed class StandbyEngineTests {
		private static readonly DateTimeOffset T0 = new(2026, 12, 11, 2, 0, 0, TimeSpan.Zero);
		private static readonly StandbySettings On = new() { Enabled = true, TestMode = false, IdleMinutes = 20, WarningSeconds = 60, MinUptimeMinutes = 15 };
		private static readonly BusyReason Work = new("Claude", "arbeitet");
		private static readonly DateTimeOffset LongAwake = T0.AddHours(-2);

		[Fact]
		public void Sleeps_only_after_idle_period_and_warning() {
			var e = new StandbyEngine();
			Assert.Equal(EngineCommand.None, e.Tick(T0, [], On, LongAwake));
			Assert.Equal(StandbyPhase.Calm, e.Phase);
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(19), [], On, LongAwake));
			Assert.Equal(EngineCommand.ShowWarning, e.Tick(T0.AddMinutes(20), [], On, LongAwake));
			Assert.Equal(T0.AddMinutes(21), e.WarningUntil);
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(20.5), [], On, LongAwake));
			Assert.Equal(EngineCommand.Sleep, e.Tick(T0.AddMinutes(21), [], On, LongAwake));
		}

		[Fact]
		public void Any_activity_resets_the_wait_and_closes_the_warning() {
			var e = new StandbyEngine();
			e.Tick(T0, [], On, LongAwake);
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(10), [Work], On, LongAwake));
			Assert.Null(e.CalmSince);
			e.Tick(T0.AddMinutes(11), [], On, LongAwake);
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(30), [], On, LongAwake));
			Assert.Equal(EngineCommand.ShowWarning, e.Tick(T0.AddMinutes(31), [], On, LongAwake));
			Assert.Equal(EngineCommand.CloseWarning, e.Tick(T0.AddMinutes(31.5), [Work], On, LongAwake));
			Assert.Equal(StandbyPhase.Busy, e.Phase);
		}

		[Fact]
		public void Cancel_restarts_the_full_wait() {
			var e = new StandbyEngine();
			e.Tick(T0, [], On, LongAwake);
			e.Tick(T0.AddMinutes(20), [], On, LongAwake);
			Assert.True(e.Cancel(T0.AddMinutes(20.2), "Handy"));
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(21), [], On, LongAwake));
			Assert.Equal(EngineCommand.ShowWarning, e.Tick(T0.AddMinutes(40.2), [], On, LongAwake));
		}

		[Fact]
		public void Test_mode_only_logs_once_per_calm_period() {
			var e = new StandbyEngine();
			var test = On with { TestMode = true };
			e.Tick(T0, [], test, LongAwake);
			Assert.Equal(EngineCommand.LogTest, e.Tick(T0.AddMinutes(20), [], test, LongAwake));
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(60), [], test, LongAwake));
			e.Tick(T0.AddMinutes(61), [Work], test, LongAwake);
			e.Tick(T0.AddMinutes(62), [], test, LongAwake);
			Assert.Equal(EngineCommand.LogTest, e.Tick(T0.AddMinutes(82), [], test, LongAwake));
		}

		[Fact]
		public void Holds_off_while_disabled_kept_awake_or_just_woken() {
			var e = new StandbyEngine();
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddHours(5), [], On with { Enabled = false }, LongAwake));
			Assert.Equal(StandbyPhase.Off, e.Phase);
			e.Tick(T0, [], On with { KeepAwakeUntil = T0.AddHours(1) }, LongAwake);
			Assert.Equal(StandbyPhase.KeepAwake, e.Phase);
			e.Tick(T0, [], On, T0.AddMinutes(-5));
			Assert.Equal(StandbyPhase.Holding, e.Phase);
			Assert.Null(e.CalmSince);
		}

		private static ActivityInputs Quiet(DateTimeOffset now) => new() {
			Now = now, InputIdleSeconds = 3600, Claude = [], Codex = [], PowerRequests = [],
			Samples = Enumerable.Range(0, 9).Select(i => new LoadSample(now.AddSeconds(-15 * i), 2, 1, 100_000, 10_000)).ToList()
		};

		[Fact]
		public void Quiet_machine_has_no_busy_reasons() {
			Assert.Empty(ActivityRules.FindBusy(Quiet(T0), On, out var load));
			Assert.NotNull(load);
		}

		[Fact]
		public void Unknown_signals_count_as_busy() {
			var busy = ActivityRules.FindBusy(Quiet(T0) with { Claude = null, Codex = null, PowerRequests = null }, On, out _);
			Assert.Equal(["Claude", "Codex", "Windows"], busy.Select(b => b.Kind));
			// Zu wenige Messpunkte (gerade gestartet): Last unbekannt = arbeitet.
			Assert.Contains(ActivityRules.FindBusy(Quiet(T0) with { Samples = [new LoadSample(T0, 0, 0, 0, 0)] }, On, out _), b => b.Kind == "Last");
		}

		[Fact]
		public void Input_load_and_requests_count_as_busy() {
			var high = Quiet(T0) with {
				InputIdleSeconds = 60,
				Samples = Enumerable.Range(0, 9).Select(i => new LoadSample(T0.AddSeconds(-15 * i), 40, 50, 20_000_000, 3_000_000)).ToList(),
				PowerRequests = ["SYSTEM: [PROCESS] chrome.exe – Audio wird wiedergegeben", "SYSTEM: [DRIVER] Realtek Audio"]
			};
			var busy = ActivityRules.FindBusy(high, On with { IgnoreRequests = ["realtek"] }, out _);
			Assert.Equal(1, busy.Count(b => b.Kind == "Eingabe"));
			Assert.Equal(4, busy.Count(b => b.Kind == "Last"));
			Assert.Single(busy, b => b.Kind == "Windows");
		}

		[Fact]
		public void Parses_german_powercfg_output() {
			const string text = """
				DISPLAY:
				Keine.

				SYSTEM:
				[DRIVER] Realtek High Definition Audio (HDAUDIO\FUNC_01&VEN_10EC)
				Ein Audiostream wird zurzeit verwendet.
				[PROCESS] \Device\HarddiskVolume3\Program Files\Google\Chrome\Application\chrome.exe
				Audio wird wiedergegeben

				AWAYMODE:
				Keine.

				EXECUTION:
				[PROCESS] \Device\HarddiskVolume3\Windows\System32\svchost.exe (wuauserv)
				Windows Update

				PERFBOOST:
				[PROCESS] \Device\HarddiskVolume3\foo.exe

				ACTIVELOCKSCREEN:
				Keine.
				""";
			var r = PowerRequestsParser.Parse(text);
			Assert.Equal(3, r.Count);
			Assert.Contains("SYSTEM: [PROCESS] chrome.exe – Audio wird wiedergegeben", r);
			Assert.Contains(r, x => x.StartsWith("EXECUTION: [PROCESS] svchost.exe (wuauserv)"));
			Assert.DoesNotContain(r, x => x.Contains("foo.exe"));
		}

		[Fact]
		public void Parses_real_workstation_output_with_mangled_umlaut() {
			// So schreibt die SYSTEM-Aufgabe auf der Workstation (OEM-Codepage: "AUSFÜHRUNG" mit Ersatzzeichen).
			const string text = "DISPLAY:\r\nKeine.\r\n\r\nSYSTEM:\r\n[DRIVER] NVIDIA High Definition Audio (HDAUDIO\\FUNC_01&VEN_10DE&DEV_00A4\\5&7bedc37&0&0001)\r\n"
				+ "Ein Audiostream wird derzeit verwendet.\r\n\r\nAWAYMODE:\r\nKeine.\r\n\r\nAUSF�HRUNG:\r\n"
				+ "[PROCESS] \\Device\\HarddiskVolume3\\Program Files\\WindowsApps\\Claude_19\\app\\claude.exe\r\nElectron\r\n\r\nPERFBOOST:\r\nKeine.\r\n\r\nACTIVELOCKSCREEN:\r\nKeine.\r\n";
			var r = PowerRequestsParser.Parse(text);
			Assert.Equal(2, r.Count);
			Assert.StartsWith("SYSTEM: [DRIVER] NVIDIA High Definition Audio", r[0]);
			Assert.Equal("AUSF�HRUNG: [PROCESS] claude.exe – Electron", r[1]);
		}

		[Fact]
		public void Codex_turn_detection() {
			const string running = """{"type":"event_msg","payload":{"type":"task_complete"}}\n{"type":"event_msg","payload":{"type":"task_started"}}""";
			const string done = """{"type":"event_msg","payload":{"type":"task_started"}}\n{"type":"event_msg","payload":{"type":"task_complete"}}""";
			Assert.True(CodexActivity.IsBusy(done, T0.AddSeconds(-30), T0));
			Assert.False(CodexActivity.IsBusy(done, T0.AddMinutes(-5), T0));
			Assert.True(CodexActivity.IsBusy(running, T0.AddMinutes(-5), T0));
			Assert.False(CodexActivity.IsBusy(running, T0.AddMinutes(-45), T0));
		}

		[Fact]
		public void Orchestrator_snapshot_detection() {
			using var doc = JsonDocument.Parse("""
				{"projects":[{"name":"XK","agents":[
				  {"name":"a","topic":"Fix","state":"Working"},
				  {"name":"b","state":"Waiting"},
				  {"name":"c","state":"Working","waitKind":"Permission"},
				  {"name":"d","state":"Silent"}],
				 "jobs":[{"type":"Build","state":"Running"},{"type":"Build","state":"Succeeded"}],
				 "leases":[{"ownerKind":"ToolCall","state":"Granted","purpose":"build"}]}]}
				""");
			var busy = OrchestratorActivity.FromSnapshot(doc.RootElement);
			Assert.Equal(4, busy.Count);
		}

		[Fact]
		public void Settings_are_clamped() {
			var s = StandbySettings.Clamp(new StandbySettings { WarningSeconds = 1, IdleMinutes = 0, Action = "shutdown" });
			Assert.Equal(10, s.WarningSeconds);
			Assert.Equal(1, s.IdleMinutes);
			Assert.Equal("sleep", s.Action);
		}
	}
}
