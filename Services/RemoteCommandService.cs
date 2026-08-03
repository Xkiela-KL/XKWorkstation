using System.Diagnostics;

namespace XKWorkstation.Services {
	public sealed record CommandResult(int ExitCode, string StdOut, string StdErr) {
		public bool Success => ExitCode == 0;
	}

	/// <summary>
	/// Führt Befehle auf der Workstation per SSH aus. Nutzt den ssh-Client des Systems
	/// (funktioniert unter Linux und Windows), Authentifizierung über den hinterlegten SSH-Key.
	/// </summary>
	public sealed class RemoteCommandService {
		private readonly SettingsService _settings;
		private readonly ILogger<RemoteCommandService> _logger;

		public RemoteCommandService(SettingsService settings, ILogger<RemoteCommandService> logger) {
			_settings = settings;
			_logger = logger;
		}

		public async Task<CommandResult> RunAsync(string remoteCommand, int timeoutSeconds = 20) {
			var s = _settings.Current;
			var psi = new ProcessStartInfo {
				FileName = "ssh",
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("BatchMode=yes");
			psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("ConnectTimeout=6");
			psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("StrictHostKeyChecking=accept-new");
			psi.ArgumentList.Add("-p"); psi.ArgumentList.Add(s.SshPort.ToString());
			psi.ArgumentList.Add($"{s.SshUser}@{s.Host}");
			psi.ArgumentList.Add(remoteCommand);

			try {
				using var process = Process.Start(psi);
				if (process is null)
					return new CommandResult(-1, "", "SSH-Prozess konnte nicht gestartet werden.");

				var stdOutTask = process.StandardOutput.ReadToEndAsync();
				var stdErrTask = process.StandardError.ReadToEndAsync();

				using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
				try {
					await process.WaitForExitAsync(cts.Token);
				}
				catch (OperationCanceledException) {
					try { process.Kill(entireProcessTree: true); } catch { /* ignorieren */ }
					return new CommandResult(-2, "", $"Zeitüberschreitung nach {timeoutSeconds} s.");
				}

				return new CommandResult(process.ExitCode, (await stdOutTask).Trim(), (await stdErrTask).Trim());
			}
			catch (Exception ex) {
				_logger.LogError(ex, "SSH-Befehl fehlgeschlagen: {Command}", remoteCommand);
				return new CommandResult(-1, "", ex.Message);
			}
		}
	}
}
