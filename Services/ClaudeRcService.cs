using XKWorkstation.Models;

namespace XKWorkstation.Services {
	/// <summary>
	/// Startet per SSH den geplanten Task "ClaudeRC" auf der Workstation. Der Task läuft mit
	/// interaktivem Logon (nicht Session 0) und öffnet dadurch ein sichtbares CMD-Fenster im
	/// aktuellen Git-Worktree, das "claude rc" ausführt.
	/// </summary>
	public sealed class ClaudeRcService {
		private const string TaskName = "ClaudeRC";

		private readonly RemoteCommandService _remote;
		private readonly ActionLogService _log;

		public ClaudeRcService(RemoteCommandService remote, ActionLogService log) {
			_remote = remote;
			_log = log;
		}

		public async Task<(bool Success, string Message)> StartAsync(ClaudeProject project, string source = "manuell") {
			if (string.IsNullOrWhiteSpace(project.Path))
				return (false, "Kein Projektpfad hinterlegt.");

			// Task Scheduler erlaubt keine Argumente bei "schtasks /run" - der Zielordner wird
			// deshalb vorab in eine Marker-Datei geschrieben, die der Task beim Start ausliest.
			// Fester Pfad statt %LOCALAPPDATA%: die Env-Variable ist für vom Task Scheduler
			// gestartete Prozesse nicht zuverlässig gesetzt.
			const string markerPath = @"C:\Users\leonl\.local\bin\claude-rc-path.txt";
			var escapedPath = project.Path.Replace("'", "''");
			var command =
				"powershell -NoProfile -Command \"" +
				$"Set-Content -Path '{markerPath}' -Value '{escapedPath}';" +
				$"schtasks /run /tn '{TaskName}'\"";

			var result = await _remote.RunAsync(command, 10);

			var label = string.IsNullOrWhiteSpace(project.Title) ? "Claude RC" : $"Claude RC – {project.Title}";
			if (result.Success) {
				_log.Add(label, $"Gestartet in \"{project.Path}\" ({source})");
				return (true, $"{label} wurde auf der Workstation gestartet.");
			}

			var error = string.IsNullOrWhiteSpace(result.StdErr) ? $"Exit-Code {result.ExitCode}" : result.StdErr;
			_log.Add(label, error, success: false);
			return (false, $"{label} konnte nicht gestartet werden: {error}");
		}
	}
}
