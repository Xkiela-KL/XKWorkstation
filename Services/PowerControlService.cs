using System.Globalization;
using XKWorkstation.Models;
using XKWorkstation.Models.Orchestration;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Services {
	public sealed class PowerControlService {
		private const string InfoCommand =
			"powershell -NoProfile -Command \"$os=Get-CimInstance Win32_OperatingSystem;" +
			"Write-Output ('NAME='+$env:COMPUTERNAME);" +
			"Write-Output ('BOOT='+$os.LastBootUpTime.ToUniversalTime().ToString('o'));" +
			"Write-Output ('MEMTOTAL='+$os.TotalVisibleMemorySize);" +
			"Write-Output ('MEMFREE='+$os.FreePhysicalMemory);" +
			"Write-Output ('LOAD='+(Get-CimInstance Win32_Processor|Measure-Object -Property LoadPercentage -Average).Average)\"";

		/// <summary>
		/// Echter Standby (S3). "rundll32 powrprof.dll,SetSuspendState 0,1,0" taugt dafür nicht: rundll32 reicht
		/// keine echten Bool-Argumente durch, der erste Parameter (bHibernate) kommt als Nicht-Null an – bei
		/// aktiviertem Ruhezustand landet der PC so immer im Ruhezustand. Deshalb wird SetSuspendState per
		/// P/Invoke mit bHibernate=false aufgerufen. Das Skript läuft Base64-kodiert in einem abgelösten Prozess,
		/// damit die SSH-Sitzung sofort zurückkehrt und kein Quoting über ssh/cmd hinweg nötig ist.
		/// </summary>
		public const string SleepScript =
			"Add-Type -Namespace XK -Name Power -MemberDefinition '[DllImport(\"powrprof.dll\", SetLastError = true)] public static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);';" +
			"[XK.Power]::SetSuspendState($false, $false, $false) | Out-Null";

		public static readonly string SleepCommand =
			"powershell -NoProfile -Command \"Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile','-EncodedCommand','" +
			Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(SleepScript)) + "'\"";

		private readonly SettingsService _settings;
		private readonly WorkstationState _state;
		private readonly ActionLogService _log;
		private readonly WakeOnLanService _wol;
		private readonly RemoteCommandService _remote;
		private readonly PowerGate? _gate;
		private readonly OrchestratorOptions _orchestratorOptions;

		public PowerControlService(
			SettingsService settings,
			WorkstationState state,
			ActionLogService log,
			WakeOnLanService wol,
			RemoteCommandService remote,
			PowerGate? gate = null,
			OrchestratorOptions? orchestratorOptions = null) {
			_settings = settings;
			_state = state;
			_log = log;
			_wol = wol;
			_remote = remote;
			_gate = gate;
			_orchestratorOptions = orchestratorOptions ?? new OrchestratorOptions();
		}

		public static string DisplayName(PowerAction action) => action switch {
			PowerAction.Wake => "Einschalten",
			PowerAction.Sleep => "Ruhemodus",
			PowerAction.Hibernate => "Ruhezustand",
			PowerAction.Restart => "Neustart",
			PowerAction.Shutdown => "Herunterfahren",
			PowerAction.Lock => "Sperren",
			_ => action.ToString()
		};

		/// <summary>
		/// Bewertet das Ergebnis eines Power-Befehls. Nur Exit-Code 0 ist ein Erfolg. Bricht bei einer
		/// Stop-Aktion die Verbindung ab ("closed") oder läuft der Befehl in eine Zeitüberschreitung,
		/// ist der Ausgang unbekannt – der PC kann schon herunterfahren oder der Befehl kam nie an.
		/// </summary>
		public static ActionOutcome ClassifyResult(CommandResult result, bool stops) {
			if (result.Success)
				return ActionOutcome.Success;
			if (result.TimedOut)
				return ActionOutcome.Unknown;
			if (stops && result.StdErr.Contains("closed", StringComparison.OrdinalIgnoreCase))
				return ActionOutcome.Unknown;
			return ActionOutcome.Failed;
		}

		/// <summary>
		/// Führt eine Energieaktion aus. Schlaf-, Ruhezustands-, Neustart- und Herunterfahr-Aktionen laufen vorher
		/// durch die Orchestrator-Prüfung (laufende Builds, Agenten, ungespeicherte Editor-Pakete). Manuelle Aktionen
		/// können eine Blockade mit <paramref name="force"/> bewusst übergehen; automatische nie.
		/// </summary>
		public async Task<(ActionOutcome Outcome, string Message)> ExecuteAsync(PowerAction action, string source = "manuell",
			ActorDto? actor = null, bool force = false) {
			string? reservation = null;
			var gateActor = actor ?? PowerGate.ScheduleActor;
			try {
				if (action == PowerAction.Wake) {
					await _wol.SendAsync(_settings.Current.MacAddress);
					_state.SetTransient(TransientState.Waking);
					_log.Add("Einschalten", $"Wake-on-LAN an {_settings.Current.MacAddress} gesendet ({source})");
					return (ActionOutcome.Success, "Magic Packet gesendet – die Workstation startet.");
				}

				if (_gate is not null && PowerGate.IsGated(action) && _state.IsOnline != false) {
					var automatic = actor is null;
					var gate = await _gate.CheckAsync(action, gateActor);
					reservation = gate.ReservationGroup;
					var proceed = gate.Decision switch {
						PowerGateDecision.Blocked => force && !automatic,
						PowerGateDecision.Unreachable => force && !automatic || automatic && (_orchestratorOptions.AutomaticPowerWhenUnreachable || await NoUserLoggedOnAsync()),
						_ => true
					};
					if (!proceed) {
						var reason = gate.Describe();
						_log.Add($"{DisplayName(action)} zurückgehalten", $"{reason} ({source})", success: false);
						return (ActionOutcome.Blocked, reason);
					}
					if (gate.Decision is PowerGateDecision.Blocked or PowerGateDecision.Unreachable)
						_log.Add($"{DisplayName(action)} trotz Hinweis", $"{gate.Describe()} – bestätigt von {gateActor.UserName}", success: false);
				}

				var (command, stops) = action switch {
					PowerAction.Sleep => (SleepCommand, true),
					PowerAction.Hibernate => ("shutdown.exe /h", true),
					PowerAction.Restart => ("shutdown.exe /r /f /t 0", true),
					PowerAction.Shutdown => ("shutdown.exe /s /f /t 0", true),
					PowerAction.Lock => ("tsdiscon || rundll32.exe user32.dll,LockWorkStation", false),
					_ => throw new ArgumentOutOfRangeException(nameof(action))
				};

				var result = await _remote.RunAsync(command, 15);

				var outcome = ClassifyResult(result, stops);
				var name = DisplayName(action);
				var error = string.IsNullOrWhiteSpace(result.StdErr) ? $"Exit-Code {result.ExitCode}" : result.StdErr;

				switch (outcome) {
					case ActionOutcome.Success:
						if (stops)
							_state.SetTransient(TransientState.Stopping);
						_log.Add(name, $"Befehl ausgeführt ({source})");
						return (outcome, $"{name} wurde ausgelöst.");

					case ActionOutcome.Unknown:
						// Die SSH-Verbindung bricht beim Herunterfahren oft ab, bevor der Exit-Code ankommt.
						// Der Statusmonitor zeigt deshalb vorläufig "fährt herunter", das Protokoll aber
						// keinen Erfolg – ob der PC wirklich aus ist, entscheidet der nächste Ping.
						if (stops)
							_state.SetTransient(TransientState.Stopping);
						_log.Add($"{name} – Ergebnis unbekannt", $"{error} ({source})", success: false);
						return (outcome, $"{name}: Ergebnis unbekannt ({error}).");

					default:
						_log.Add(name, error, success: false);
						await ReleaseReservationAsync(reservation, gateActor);
						return (outcome, $"{name} fehlgeschlagen: {error}");
				}
			}
			catch (Exception ex) {
				_log.Add(DisplayName(action), ex.Message, success: false);
				await ReleaseReservationAsync(reservation, gateActor);
				return (ActionOutcome.Failed, ex.Message);
			}
		}

		/// <summary>
		/// Der Orchestrator läuft nur in einer angemeldeten Benutzersitzung. Ist niemand angemeldet (z. B. nach einem
		/// Neustart), kann dort auch keine Agentenarbeit laufen – dann darf der Zeitplan trotz fehlendem Orchestrator wirken.
		/// "quser" endet ohne Sitzungen mit Exit-Code 1 und leerer Ausgabe.
		/// </summary>
		private async Task<bool> NoUserLoggedOnAsync() {
			var result = await _remote.RunAsync("quser", 10);
			var none = !result.TimedOut && result.ExitCode == 1 && string.IsNullOrWhiteSpace(result.StdOut);
			if (none)
				_log.Add("Energieaktion ohne Orchestrator", "Kein Benutzer an der Workstation angemeldet – keine laufende Agentenarbeit möglich.", isSystem: true);
			return none;
		}

		private async Task ReleaseReservationAsync(string? group, ActorDto actor) {
			if (group is not null && _gate is not null)
				await _gate.ReleaseAsync(group, actor);
		}

		/// <summary>Fragt Systeminformationen (Hostname, Boot-Zeit, CPU, RAM) per SSH ab.</summary>
		public async Task<bool> QueryInfoAsync() {
			var result = await _remote.RunAsync(InfoCommand, 25);
			if (!result.Success)
				return false;

			string? name = null;
			DateTimeOffset? boot = null;
			double? memTotal = null, memFree = null, load = null;

			foreach (var line in result.StdOut.Split('\n')) {
				var idx = line.IndexOf('=');
				if (idx <= 0)
					continue;
				var key = line[..idx].Trim();
				var value = line[(idx + 1)..].Trim();
				switch (key) {
					case "NAME":
						name = value;
						break;
					case "BOOT":
						if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var b))
							boot = b;
						break;
					case "MEMTOTAL":
						memTotal = ParseDouble(value);
						break;
					case "MEMFREE":
						memFree = ParseDouble(value);
						break;
					case "LOAD":
						load = ParseDouble(value);
						break;
				}
			}

			double? memUsedPct = memTotal is > 0 && memFree is not null
				? Math.Round((1 - memFree.Value / memTotal.Value) * 100, 0)
				: null;

			_state.RemoteInfo = new RemoteInfo(name, boot, load, memUsedPct, DateTimeOffset.Now);
			_state.Notify();
			return true;
		}

		private static double? ParseDouble(string value) =>
			double.TryParse(value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : null;
	}
}
