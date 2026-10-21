using System.Diagnostics;
using System.Globalization;
using XKWorkstation.Models;
using XKWorkstation.Services.Validation;

namespace XKWorkstation.Services {
	public sealed record CommandResult(int ExitCode, string StdOut, string StdErr) {
		/// <summary>Exit-Code bei Zeitüberschreitung (Prozess wurde beendet, Ergebnis unbekannt).</summary>
		public const int TimeoutExitCode = -2;

		public bool Success => ExitCode == 0;
		public bool TimedOut => ExitCode == TimeoutExitCode;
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

		/// <summary>Exit-Code, wenn der Befehl wegen ungültiger Verbindungsdaten gar nicht erst gestartet wurde.</summary>
		public const int InvalidSettingsExitCode = -3;

		/// <summary>
		/// Baut die ssh-Argumente. Host und Benutzer werden per Allowlist geprüft, und "--" beendet die
		/// Optionsauswertung vor dem Ziel – ein Wert wie "-oProxyCommand=…" kann so nie als Option gelten.
		/// </summary>
		public static bool TryBuildArguments(WorkstationSettings s, string remoteCommand, out List<string> arguments, out string? error) {
			arguments = new List<string>();
			error = InputValidators.ValidateSshConnection(s.Host, s.SshUser, s.SshPort);
			if (error is not null)
				return false;

			arguments.AddRange([
				"-o", "BatchMode=yes",
				"-o", "ConnectTimeout=6",
				"-o", "StrictHostKeyChecking=accept-new",
				"-p", s.SshPort.ToString(CultureInfo.InvariantCulture),
				"--",
				$"{s.SshUser}@{s.Host}",
				remoteCommand
			]);
			return true;
		}

		public async Task<CommandResult> RunAsync(string remoteCommand, int timeoutSeconds = 20) {
			if (!TryBuildArguments(_settings.Current, remoteCommand, out var arguments, out var error)) {
				_logger.LogWarning("SSH-Befehl abgelehnt, Einstellungen ungültig: {Error}", error);
				return new CommandResult(InvalidSettingsExitCode, "", $"Ungültige SSH-Einstellungen: {error}");
			}

			var psi = new ProcessStartInfo {
				FileName = "ssh",
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			foreach (var argument in arguments)
				psi.ArgumentList.Add(argument);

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
					return new CommandResult(CommandResult.TimeoutExitCode, "", $"Zeitüberschreitung nach {timeoutSeconds} s.");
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
