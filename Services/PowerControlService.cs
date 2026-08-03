using System.Globalization;
using XKWorkstation.Models;

namespace XKWorkstation.Services {
	public sealed class PowerControlService {
		private const string InfoCommand =
			"powershell -NoProfile -Command \"$os=Get-CimInstance Win32_OperatingSystem;" +
			"Write-Output ('NAME='+$env:COMPUTERNAME);" +
			"Write-Output ('BOOT='+$os.LastBootUpTime.ToUniversalTime().ToString('o'));" +
			"Write-Output ('MEMTOTAL='+$os.TotalVisibleMemorySize);" +
			"Write-Output ('MEMFREE='+$os.FreePhysicalMemory);" +
			"Write-Output ('LOAD='+(Get-CimInstance Win32_Processor|Measure-Object -Property LoadPercentage -Average).Average)\"";

		private readonly SettingsService _settings;
		private readonly WorkstationState _state;
		private readonly ActionLogService _log;
		private readonly WakeOnLanService _wol;
		private readonly RemoteCommandService _remote;

		public PowerControlService(
			SettingsService settings,
			WorkstationState state,
			ActionLogService log,
			WakeOnLanService wol,
			RemoteCommandService remote) {
			_settings = settings;
			_state = state;
			_log = log;
			_wol = wol;
			_remote = remote;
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

		public async Task<(bool Success, string Message)> ExecuteAsync(PowerAction action, string source = "manuell") {
			try {
				if (action == PowerAction.Wake) {
					await _wol.SendAsync(_settings.Current.MacAddress);
					_state.SetTransient(TransientState.Waking);
					_log.Add("Einschalten", $"Wake-on-LAN an {_settings.Current.MacAddress} gesendet ({source})");
					return (true, "Magic Packet gesendet – die Workstation startet.");
				}

				var (command, stops) = action switch {
					PowerAction.Sleep => ("powershell -NoProfile -Command \"Start-Process rundll32.exe -ArgumentList 'powrprof.dll,SetSuspendState 0,1,0'\"", true),
					PowerAction.Hibernate => ("shutdown.exe /h", true),
					PowerAction.Restart => ("shutdown.exe /r /f /t 0", true),
					PowerAction.Shutdown => ("shutdown.exe /s /f /t 0", true),
					PowerAction.Lock => ("tsdiscon || rundll32.exe user32.dll,LockWorkStation", false),
					_ => throw new ArgumentOutOfRangeException(nameof(action))
				};

				var result = await _remote.RunAsync(command, 15);

				// Bei Stop-Aktionen bricht die SSH-Verbindung oft ab, bevor der Exit-Code
				// sauber übertragen wird – das gilt trotzdem als Erfolg.
				var ok = result.ExitCode == 0
					|| (stops && result.StdErr.Contains("closed", StringComparison.OrdinalIgnoreCase))
					|| (stops && result.ExitCode == -2);

				var name = DisplayName(action);
				if (ok) {
					if (stops)
						_state.SetTransient(TransientState.Stopping);
					_log.Add(name, $"Befehl ausgeführt ({source})");
					return (true, $"{name} wurde ausgelöst.");
				}

				var error = string.IsNullOrWhiteSpace(result.StdErr) ? $"Exit-Code {result.ExitCode}" : result.StdErr;
				_log.Add(name, error, success: false);
				return (false, $"{name} fehlgeschlagen: {error}");
			}
			catch (Exception ex) {
				_log.Add(DisplayName(action), ex.Message, success: false);
				return (false, ex.Message);
			}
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
