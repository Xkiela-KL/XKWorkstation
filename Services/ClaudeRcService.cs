using System.Text;
using XKWorkstation.Models;
using XKWorkstation.Models.Orchestration;
using XKWorkstation.Services.Orchestration;
using XKWorkstation.Services.Validation;

namespace XKWorkstation.Services {
	/// <summary>
	/// Startet per SSH den geplanten Task "ClaudeRC" auf der Workstation. Der Task läuft mit
	/// interaktivem Logon (nicht Session 0) und öffnet dadurch ein sichtbares CMD-Fenster im
	/// aktuellen Git-Worktree, das "claude rc" ausführt.
	/// </summary>
	public sealed class ClaudeRcService {
		private const string TaskName = "ClaudeRC";

		// Fester Pfad statt %LOCALAPPDATA%: die Env-Variable ist für vom Task Scheduler
		// gestartete Prozesse nicht zuverlässig gesetzt.
		private const string MarkerPath = @"C:\Users\leonl\.local\bin\claude-rc-path.txt";

		private readonly RemoteCommandService _remote;
		private readonly ActionLogService _log;
		private readonly OrchestratorProjection? _projection;
		private readonly OrchestratorClient? _orchestrator;

		public ClaudeRcService(RemoteCommandService remote, ActionLogService log, OrchestratorProjection? projection = null,
			OrchestratorClient? orchestrator = null) {
			_remote = remote;
			_log = log;
			_projection = projection;
			_orchestrator = orchestrator;
		}

		/// <summary>Ordnet einen Pfad einem vom Orchestrator verwalteten Projekt/Worktree zu.</summary>
		public static (string ProjectId, string WorktreeId)? MatchManaged(HostSnapshot? snapshot, string path) {
			if (snapshot is null)
				return null;
			static string N(string p) => p.Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
			var target = N(path);
			foreach (var p in snapshot.Projects) {
				var wt = p.Worktrees.FirstOrDefault(w => !w.Missing && N(w.Path) == target);
				if (wt is not null)
					return (p.Id, wt.Id);
				if (N(p.RepoRoot) == target)
					return (p.Id, "main");
			}
			return null;
		}

		/// <summary>
		/// Baut den Remote-Befehl. Task Scheduler erlaubt keine Argumente bei "schtasks /run" – der Zielordner
		/// wird deshalb vorab in eine Marker-Datei geschrieben, die der Task beim Start ausliest.
		/// Der Pfad wird nie roh in den Befehl eingesetzt, sondern Base64-kodiert (UTF-8) übergeben und erst in
		/// PowerShell dekodiert; der Befehlsstring enthält so nur feste Zeichen plus [A-Za-z0-9+/=].
		/// Schlägt das Schreiben des Markers fehl, endet der Befehl mit Exit-Code 1 und der Task wird nicht gestartet.
		/// </summary>
		public static string BuildStartCommand(string projectPath) {
			if (!InputValidators.IsValidWindowsProjectPath(projectPath))
				throw new ArgumentException("Ungültiger Projektpfad.", nameof(projectPath));

			var encodedPath = Convert.ToBase64String(Encoding.UTF8.GetBytes(projectPath));
			return
				"powershell -NoProfile -NonInteractive -Command \"" +
				"$ErrorActionPreference='Stop';" +
				"try{" +
				$"$p=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{encodedPath}'));" +
				$"[IO.File]::WriteAllText('{MarkerPath}',$p,[Text.UTF8Encoding]::new($false));" +
				$"schtasks /run /tn '{TaskName}';" +
				"exit $LASTEXITCODE" +
				"}catch{" +
				"[Console]::Error.WriteLine($_.Exception.Message);" +
				"exit 1" +
				"}\"";
		}

		/// <summary>
		/// Startet claude rc. Ist das Projekt im Orchestrator registriert und dieser verbunden, läuft der Start als
		/// geprüfter Job (Rechte, Audit, keine Markerdatei). Sonst bleibt der bisherige Weg über den geplanten Task.
		/// </summary>
		public async Task<(ActionOutcome Outcome, string Message)> StartAsync(ClaudeProject project, string source = "manuell", ActorDto? actor = null) {
			var label = string.IsNullOrWhiteSpace(project.Title) ? "Claude RC" : $"Claude RC – {project.Title}";

			if (string.IsNullOrWhiteSpace(project.Path))
				return (ActionOutcome.Failed, "Kein Projektpfad hinterlegt.");

			if (actor is not null && _orchestrator is not null && _projection is { IsConnected: true }
				&& MatchManaged(_projection.Latest, project.Path) is { } managed) {
				var job = await _orchestrator.SubmitJobAsync(managed.ProjectId, "ClaudeStart", new { worktreeId = managed.WorktreeId },
					Guid.NewGuid().ToString("N"), actor);
				_log.Add(label, job.Ok ? $"Start über XKOrchestrator angefordert ({managed.ProjectId}/{managed.WorktreeId}, {source})" : job.Message, success: job.Ok);
				return job.Ok
					? (ActionOutcome.Success, $"{label}: Start über XKOrchestrator angefordert.")
					: (ActionOutcome.Failed, $"{label}: {job.Message}");
			}

			if (!InputValidators.IsValidWindowsProjectPath(project.Path)) {
				_log.Add(label, "Ungültiger Projektpfad – Start abgelehnt.", success: false);
				return (ActionOutcome.Failed, $"{label}: Ungültiger Projektpfad. Bitte in den Einstellungen korrigieren.");
			}

			var result = await _remote.RunAsync(BuildStartCommand(project.Path), 10);

			if (result.Success) {
				_log.Add(label, $"Gestartet in \"{project.Path}\" ({source})");
				return (ActionOutcome.Success, $"{label} wurde auf der Workstation gestartet.");
			}

			var error = string.IsNullOrWhiteSpace(result.StdErr) ? $"Exit-Code {result.ExitCode}" : result.StdErr;
			if (result.TimedOut) {
				_log.Add($"{label} – Ergebnis unbekannt", $"{error} ({source})", success: false);
				return (ActionOutcome.Unknown, $"{label}: Ergebnis unbekannt ({error}).");
			}

			_log.Add(label, error, success: false);
			return (ActionOutcome.Failed, $"{label} konnte nicht gestartet werden: {error}");
		}
	}
}
