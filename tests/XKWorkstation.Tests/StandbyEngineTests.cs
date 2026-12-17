using System.Text.Json;
using XKStandby.Core;

namespace XKWorkstation.Tests {
	public sealed class StandbyEngineTests {
		private static readonly DateTimeOffset T0 = new(2026, 12, 11, 2, 0, 0, TimeSpan.Zero);
		/// <summary>Der gewünschte Produktivmodus: ein Countdown über 5 Minuten, Vorwarnung 60 s darin.</summary>
		private static readonly StandbySettings On = new() { Enabled = true, TestMode = false, IdleMinutes = 5, WarningSeconds = 60, MinUptimeMinutes = 15 };
		private static readonly BusyReason Work = new("Claude", "arbeitet");
		private static readonly DateTimeOffset LongAwake = T0.AddHours(-2);
		/// <summary>Letzte Eingabe lange her.</summary>
		private const int NoInput = 3600;

		/// <summary>Trockenlauf: Ticks alle 15 s wie der Agent (plus pünktliche Zusatzprüfung zu NextDue).</summary>
		private static List<(DateTimeOffset At, EngineCommand Cmd)> Run(StandbyEngine e, StandbySettings s, DateTimeOffset from, DateTimeOffset to,
			Func<DateTimeOffset, IReadOnlyList<BusyReason>> busy, Func<DateTimeOffset, int> inputIdle) {
			var log = new List<(DateTimeOffset, EngineCommand)>();
			var t = from;
			while (t <= to) {
				var cmd = e.Tick(t, busy(t), s, LongAwake, inputIdle(t));
				if (cmd != EngineCommand.None)
					log.Add((t, cmd));
				if (cmd == EngineCommand.Sleep)
					break; // Hier würde der PC schlafen (im Test nur protokolliert).
				var next = t.AddSeconds(15);
				if (e.NextDue(s) is { } due && due > t && due < next)
					next = due;
				t = next;
			}
			return log;
		}

		[Fact]
		public void One_countdown_of_five_minutes_including_the_warning() {
			var e = new StandbyEngine();
			// Letzte Eingabe um T0, ab T0 arbeitet nichts mehr.
			var log = Run(e, On, T0, T0.AddMinutes(10), _ => [], t => (int)(t - T0).TotalSeconds);
			Assert.Equal([(T0.AddMinutes(4), EngineCommand.ShowWarning), (T0.AddMinutes(5), EngineCommand.Sleep)], log);
		}

		[Fact]
		public void Countdown_starts_at_last_input_not_after_a_separate_input_deadline() {
			var e = new StandbyEngine();
			// Seit T0-10 arbeitet nichts; letzte Eingabe T0-3 -> nur noch 2 Minuten bis Standby, keine 15 + 5 Minuten.
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(-10), [], On, LongAwake, 600));
			Assert.Equal(EngineCommand.None, e.Tick(T0, [], On, LongAwake, 180));
			Assert.Equal(T0.AddMinutes(-3), e.CalmSince);
			Assert.Equal(T0.AddMinutes(2), e.FiresAt(On));
			Assert.Equal(EngineCommand.ShowWarning, e.Tick(T0.AddMinutes(1), [], On, LongAwake, 240));
			Assert.Equal(T0.AddMinutes(2), e.WarningUntil);
			Assert.Equal(EngineCommand.Sleep, e.Tick(T0.AddMinutes(2), [], On, LongAwake, 300));
		}

		[Fact]
		public void Blockers_that_end_later_than_the_last_input_start_the_countdown() {
			var e = new StandbyEngine();
			e.Tick(T0, [Work], On, LongAwake, NoInput);
			Assert.Equal(StandbyPhase.Busy, e.Phase);
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(1), [], On, LongAwake, NoInput));
			Assert.Equal(T0.AddMinutes(1), e.CalmSince);
			Assert.Equal(T0.AddMinutes(6), e.FiresAt(On));
		}

		[Fact]
		public void Input_shortly_before_the_end_resets_the_countdown() {
			var e = new StandbyEngine();
			var input = T0.AddSeconds(220); // kurz bevor die Vorwarnung käme
			var log = Run(e, On, T0, T0.AddMinutes(15), _ => [], t => (int)(t - (t >= input ? input : T0)).TotalSeconds);
			Assert.Equal([(input.AddMinutes(4), EngineCommand.ShowWarning), (input.AddMinutes(5), EngineCommand.Sleep)], log);
		}

		[Fact]
		public void Input_during_the_warning_closes_it_and_restarts_from_that_input() {
			var e = new StandbyEngine();
			var input = T0.AddSeconds(290); // 10 s vor Ablauf
			var log = Run(e, On, T0, T0.AddMinutes(15), _ => [], t => (int)(t - (t >= input ? input : T0)).TotalSeconds);
			Assert.Equal([
				(T0.AddMinutes(4), EngineCommand.ShowWarning),
				(T0.AddSeconds(300), EngineCommand.CloseWarning), // erste Prüfung nach der Eingabe – kein Standby
				(input.AddMinutes(4), EngineCommand.ShowWarning),
				(input.AddMinutes(5), EngineCommand.Sleep)
			], log);
		}

		[Fact]
		public void Several_agents_any_one_working_blocks_and_resets() {
			var e = new StandbyEngine();
			BusyReason[] claudeA = [new("Claude", "Projekt A: arbeitet")], codex = [new("Codex", "Codex-Sitzung arbeitet")];
			// Claude A bis +3 Min, Codex von +2 bis +7 Min, danach Ruhe.
			IReadOnlyList<BusyReason> Busy(DateTimeOffset t) =>
				[.. t < T0.AddMinutes(3) ? claudeA : [], .. t >= T0.AddMinutes(2) && t < T0.AddMinutes(7) ? codex : []];
			var log = Run(e, On, T0, T0.AddMinutes(20), Busy, _ => NoInput);
			Assert.Equal([(T0.AddMinutes(11), EngineCommand.ShowWarning), (T0.AddMinutes(12), EngineCommand.Sleep)], log);
		}

		[Fact]
		public void Agent_starting_during_the_warning_cancels_it() {
			var e = new StandbyEngine();
			var log = Run(e, On, T0, T0.AddMinutes(4.5), t => t >= T0.AddSeconds(270) ? [Work] : [], _ => NoInput);
			Assert.Equal([(T0.AddMinutes(4), EngineCommand.ShowWarning), (T0.AddSeconds(270), EngineCommand.CloseWarning)], log);
			Assert.Equal(StandbyPhase.Busy, e.Phase);
			Assert.Equal("Vorwarnung abgebrochen: arbeitet", e.LastMessage);
		}

		[Fact]
		public void Unknown_agent_status_never_counts_down() {
			var e = new StandbyEngine();
			var unknown = ActivityRules.FindBusy(Quiet(T0) with { Claude = null }, On, out _);
			var log = Run(e, On, T0, T0.AddHours(1), _ => unknown, _ => NoInput);
			Assert.Empty(log);
			Assert.Equal(StandbyPhase.Busy, e.Phase);
			Assert.Null(e.CalmSince);
		}

		[Fact]
		public void Cancel_restarts_the_full_countdown() {
			var e = new StandbyEngine();
			e.Tick(T0, [], On, LongAwake, NoInput);
			Assert.Equal(EngineCommand.ShowWarning, e.Tick(T0.AddMinutes(4), [], On, LongAwake, NoInput));
			Assert.True(e.Cancel(T0.AddMinutes(4.5), "Pop-up am PC"));
			Assert.Equal(StandbyPhase.Calm, e.Phase);
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(5), [], On, LongAwake, NoInput));
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(8.4), [], On, LongAwake, NoInput));
			Assert.Equal(EngineCommand.ShowWarning, e.Tick(T0.AddMinutes(8.5), [], On, LongAwake, NoInput));
			Assert.Equal(EngineCommand.Sleep, e.Tick(T0.AddMinutes(9.5), [], On, LongAwake, NoInput));
		}

		[Fact]
		public void Late_check_still_shows_the_full_warning() {
			var e = new StandbyEngine();
			e.Tick(T0, [], On, LongAwake, NoInput);
			Assert.Equal(EngineCommand.ShowWarning, e.Tick(T0.AddMinutes(4.9), [], On, LongAwake, NoInput));
			Assert.Equal(T0.AddMinutes(5.9), e.WarningUntil);
		}

		[Fact]
		public void Input_jitter_does_not_cancel_or_shift() {
			var e = new StandbyEngine();
			var input = T0.AddMinutes(-1);
			e.Tick(T0.AddMinutes(-2), [], On, LongAwake, NoInput);
			e.Tick(T0, [], On, LongAwake, 60);
			// InputIdleSeconds wird ganzzahlig gemeldet: 1 s Unschärfe darf nichts verschieben.
			e.Tick(T0.AddSeconds(15.6), [], On, LongAwake, 74);
			Assert.Equal(input, e.CalmSince);
		}

		[Fact]
		public void Test_mode_only_logs_once_per_calm_period() {
			var e = new StandbyEngine();
			var test = On with { TestMode = true };
			e.Tick(T0, [], test, LongAwake, NoInput);
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(4), [], test, LongAwake, NoInput));
			Assert.Equal(EngineCommand.LogTest, e.Tick(T0.AddMinutes(5), [], test, LongAwake, NoInput));
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(60), [], test, LongAwake, NoInput));
			// Neue Eingabe -> neue Ruhephase.
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddMinutes(61), [], test, LongAwake, 0));
			Assert.Equal(EngineCommand.LogTest, e.Tick(T0.AddMinutes(66), [], test, LongAwake, 300));
			e.Tick(T0.AddMinutes(67), [Work], test, LongAwake, NoInput);
			e.Tick(T0.AddMinutes(68), [], test, LongAwake, NoInput);
			Assert.Equal(EngineCommand.LogTest, e.Tick(T0.AddMinutes(73), [], test, LongAwake, NoInput));
		}

		[Fact]
		public void Holds_off_while_disabled_kept_awake_or_just_woken() {
			var e = new StandbyEngine();
			Assert.Equal(EngineCommand.None, e.Tick(T0.AddHours(5), [], On with { Enabled = false }, LongAwake, NoInput));
			Assert.Equal(StandbyPhase.Off, e.Phase);
			e.Tick(T0, [], On with { KeepAwakeUntil = T0.AddHours(1) }, LongAwake, NoInput);
			Assert.Equal(StandbyPhase.KeepAwake, e.Phase);
			e.Tick(T0, [], On, T0.AddMinutes(-5), NoInput);
			Assert.Equal(StandbyPhase.Holding, e.Phase);
			Assert.Null(e.CalmSince);
		}

		[Fact]
		public void Next_due_points_at_warning_and_sleep() {
			var e = new StandbyEngine();
			e.Tick(T0, [], On, LongAwake, NoInput);
			Assert.Equal(T0.AddMinutes(4), e.NextDue(On));
			e.Tick(T0.AddMinutes(4), [], On, LongAwake, NoInput);
			Assert.Equal(T0.AddMinutes(5), e.NextDue(On));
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
			// Eingabe ist keine eigene Frist mehr, sondern setzt den einen Countdown zurück (siehe Engine-Tests).
			Assert.DoesNotContain(busy, b => b.Kind == "Eingabe");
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
			// Vorwarnung liegt im Countdown: nie länger als er.
			Assert.Equal(60, StandbySettings.Clamp(new StandbySettings { IdleMinutes = 1, WarningSeconds = 300 }).WarningSeconds);
			Assert.Equal(60, StandbySettings.Clamp(new StandbySettings { IdleMinutes = 5, WarningSeconds = 60 }).WarningSeconds);
		}

		[Fact]
		public void Web_settings_stay_authoritative_and_old_files_keep_the_mode() {
			var dir = Directory.CreateTempSubdirectory("xkstandby-");
			try {
				// Alte Website-Datei mit der früheren separaten Eingabefrist: Modus bleibt, die Frist fällt weg.
				var file = Path.Combine(dir.FullName, "standby.json");
				File.WriteAllText(file, """{"enabled":true,"testMode":false,"idleMinutes":5,"warningSeconds":60,"minUptimeMinutes":15,"action":"sleep","inputIdleMinutes":15,"ignoreRequests":["Realtek"]}""");
				var desired = XKWorkstation.Services.Standby.StandbyService.Load(file);
				Assert.True(desired.Enabled);
				Assert.False(desired.TestMode);
				Assert.Equal(5, desired.IdleMinutes);
				Assert.Equal(60, desired.WarningSeconds);
				Assert.DoesNotContain("inputIdle", JsonSerializer.Serialize(desired, StandbyJson.Options));

				// Status eines alten Agents (mit inputIdleMinutes) gilt nach dem Lesen als synchron – keine Schleife.
				var oldAgent = JsonSerializer.Deserialize<StandbyStatus>(
					"""{"phase":"Busy","settings":{"enabled":true,"testMode":false,"idleMinutes":5,"warningSeconds":60,"minUptimeMinutes":15,"action":"sleep","inputIdleMinutes":15,"ignoreRequests":["Realtek"]}}""",
					StandbyJson.Options)!;
				Assert.True(XKWorkstation.Services.Standby.StandbyService.Same(oldAgent.Settings, desired));

				// Lokal am PC geänderte Werte weichen ab -> die Website schreibt ihre (maßgeblichen) Einstellungen zurück.
				Assert.False(XKWorkstation.Services.Standby.StandbyService.Same(desired with { IdleMinutes = 20 }, desired));
				Assert.False(XKWorkstation.Services.Standby.StandbyService.Same(desired with { TestMode = true }, desired));
				// Was die Website schreibt, liest der Agent unverändert wieder (Rundreise).
				var written = JsonSerializer.Serialize(desired, StandbyJson.Options);
				var readByAgent = StandbySettings.Clamp(JsonSerializer.Deserialize<StandbySettings>(written, StandbyJson.Options)!);
				Assert.True(XKWorkstation.Services.Standby.StandbyService.Same(readByAgent, desired));
			} finally {
				dir.Delete(true);
			}
		}
	}
}
