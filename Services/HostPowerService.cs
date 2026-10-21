using System.Diagnostics;

namespace XKWorkstation.Services {
	/// <summary>
	/// Steuert das Herunterfahren/den Neustart des lokalen Hosts (Raspberry Pi), auf dem XKWorkstation selbst läuft.
	/// Im Gegensatz zu <see cref="PowerControlService"/> gibt es hier kein Remote-Ziel und keine SSH-Verbindung -
	/// der Befehl läuft direkt im Prozess dieser App über "sudo".
	/// </summary>
	public sealed class HostPowerService {
		private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);

		private readonly ActionLogService _log;
		private readonly ILogger<HostPowerService> _logger;

		public HostPowerService(ActionLogService log, ILogger<HostPowerService> logger) {
			_log = log;
			_logger = logger;
		}

		public Task<(bool Success, string Message)> ShutdownAsync(string source = "manuell") =>
			RunLocalAsync("shutdown -h now", "Raspberry herunterfahren", source);

		public Task<(bool Success, string Message)> RestartAsync(string source = "manuell") =>
			RunLocalAsync("shutdown -r now", "Raspberry neustarten", source);

		private async Task<(bool Success, string Message)> RunLocalAsync(string arguments, string label, string source) {
			try {
				var psi = new ProcessStartInfo {
					FileName = "sudo",
					Arguments = arguments,
					UseShellExecute = false,
					CreateNoWindow = true,
					RedirectStandardOutput = true,
					RedirectStandardError = true
				};

				using var process = Process.Start(psi);
				if (process is null) {
					var msg = $"{label}: Prozess konnte nicht gestartet werden.";
					_log.Add(label, msg, success: false);
					return (false, msg);
				}

				// stdout und stderr parallel leeren, sonst kann ein voller Puffer den Prozess blockieren.
				var stdOutTask = process.StandardOutput.ReadToEndAsync();
				var stdErrTask = process.StandardError.ReadToEndAsync();

				using var cts = new CancellationTokenSource(CommandTimeout);
				try {
					await process.WaitForExitAsync(cts.Token);
				}
				catch (OperationCanceledException) {
					try { process.Kill(entireProcessTree: true); } catch { /* ignorieren */ }
					var msg = $"{label}: Ergebnis unbekannt (Zeitüberschreitung nach {CommandTimeout.TotalSeconds:0} s).";
					_logger.LogWarning("{Message}", msg);
					_log.Add(label, msg, success: false);
					return (false, msg);
				}

				await stdOutTask;
				var stderr = (await stdErrTask).Trim();

				if (process.ExitCode != 0) {
					var msg = $"{label} fehlgeschlagen (Exit {process.ExitCode}): {stderr}";
					_logger.LogWarning("{Message}", msg);
					_log.Add(label, msg, success: false);
					return (false, msg);
				}

				_log.Add(label, $"Befehl \"sudo {arguments}\" ausgeführt ({source}).", success: true);
				return (true, $"{label} eingeleitet.");
			}
			catch (Exception ex) {
				var msg = $"{label} fehlgeschlagen: {ex.Message}";
				_logger.LogWarning(ex, "{Label} fehlgeschlagen", label);
				_log.Add(label, msg, success: false);
				return (false, msg);
			}
		}
	}
}
