using System.Security.Claims;
using BlazorBootstrap;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using XKWorkstation.Models.Orchestration;
using XKWorkstation.Services;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Components.Projects {
	/// <summary>Gemeinsame Basis der Projects-Seiten: Projektion abonnieren, Benutzerrolle, Befehle mit Rückmeldung.</summary>
	public abstract class ProjectPageBase : ComponentBase, IDisposable {
		[Inject] protected OrchestratorProjection Projection { get; set; } = default!;
		[Inject] protected ProjectCommandService Commands { get; set; } = default!;
		[Inject] protected OrchestratorClient Client { get; set; } = default!;
		[Inject] protected ToastService Toast { get; set; } = default!;
		[Inject] protected WorkstationState Workstation { get; set; } = default!;

		[CascadingParameter] private Task<AuthenticationState> AuthStateTask { get; set; } = default!;

		[Parameter] public string? ProjectId { get; set; }

		protected ClaimsPrincipal User { get; private set; } = new();
		protected bool CanOperate => ProjectAccess.CanOperate(User);
		protected bool CanMaintain => ProjectAccess.CanMaintain(User);
		protected ProjectSnapshot? Project => ProjectId is null ? null : Projection.Project(ProjectId);
		protected bool Busy { get; set; }

		private Timer? _tick;

		protected override async Task OnInitializedAsync() {
			User = (await AuthStateTask).User;
			Projection.Changed += OnChanged;
			// Relative Zeitangaben und Veraltet-Anzeige auch ohne neue Daten aktualisieren.
			_tick = new Timer(_ => OnChanged(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
		}

		private void OnChanged() => _ = InvokeAsync(StateHasChanged);

		/// <summary>Führt einen Befehl aus und meldet das Ergebnis; doppelte Klicks während der Ausführung werden ignoriert.</summary>
		protected async Task<bool> RunAsync(Func<Task<OrchestratorReply>> command, string success) {
			if (Busy)
				return false;
			Busy = true;
			StateHasChanged();
			try {
				var result = await command();
				Toast.Notify(new ToastMessage {
					Type = result.Ok ? ToastType.Success : result.Status is 409 or 403 ? ToastType.Warning : ToastType.Danger,
					Message = result.Ok ? success : result.Message
				});
				return result.Ok;
			}
			finally {
				Busy = false;
				StateHasChanged();
			}
		}

		public virtual void Dispose() {
			Projection.Changed -= OnChanged;
			_tick?.Dispose();
			GC.SuppressFinalize(this);
		}
	}

	public static class Fmt {
		public static string Rel(DateTimeOffset? time) {
			if (time is not { } t)
				return "–";
			var delta = DateTimeOffset.UtcNow - t.ToUniversalTime();
			if (delta < TimeSpan.FromSeconds(10))
				return "gerade eben";
			if (delta < TimeSpan.FromMinutes(1))
				return $"vor {(int)delta.TotalSeconds} s";
			if (delta < TimeSpan.FromHours(1))
				return $"vor {(int)delta.TotalMinutes} Min";
			if (delta < TimeSpan.FromHours(24))
				return $"vor {(int)delta.TotalHours} Std";
			return t.ToLocalTime().ToString("dd.MM. HH:mm");
		}

		public static string Abs(DateTimeOffset? time) => time?.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") ?? "";

		public static string Short(string? sha) => string.IsNullOrEmpty(sha) ? "–" : sha.Length > 10 ? sha[..10] : sha;

		public static string Duration(TimeSpan t) =>
			t.TotalHours >= 1 ? $"{(int)t.TotalHours} Std {t.Minutes} Min" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} Min" : $"{Math.Max(0, (int)t.TotalSeconds)} s";

		/// <summary>Statusdarstellung: Klasse für Farbe plus Icon und Text, damit Zustand nie nur über Farbe erkennbar ist.</summary>
		public static (string Css, string Icon, string Text) AgentState(string state) => state switch {
			"Working" => ("ok", "bi-lightning-charge-fill", "Arbeitet"),
			"Waiting" => ("info", "bi-hourglass-split", "Wartet auf Eingabe"),
			"Silent" => ("warn", "bi-question-circle", "Still (keine Ereignisse)"),
			"Registered" => ("dim", "bi-bookmark", "Registriert, unbeobachtet"),
			"Ended" => ("dim", "bi-stop-circle", "Beendet"),
			"Crashed" => ("danger", "bi-exclamation-octagon", "Abgebrochen"),
			_ => ("dim", "bi-dash-circle", state)
		};

		public static (string Css, string Icon, string Text) JobState(string state) => state switch {
			"Succeeded" => ("ok", "bi-check-circle-fill", "Erfolgreich"),
			"Failed" => ("danger", "bi-x-octagon-fill", "Fehlgeschlagen"),
			"Rejected" => ("danger", "bi-slash-circle", "Abgelehnt"),
			"Cancelled" => ("dim", "bi-x-circle", "Abgebrochen"),
			"Blocked" => ("warn", "bi-sign-stop", "Blockiert"),
			"AwaitingApproval" => ("warn", "bi-shield-exclamation", "Wartet auf Freigabe"),
			"OutcomeUnknown" or "Reconciling" => ("danger", "bi-question-octagon-fill", "Ergebnis unbekannt"),
			"Queued" => ("info", "bi-list-ol", "In Warteschlange"),
			"Requested" or "Validating" => ("info", "bi-hourglass", "Wird geprüft"),
			"CancelRequested" => ("warn", "bi-x-circle", "Abbruch angefordert"),
			"Snapshotting" => ("info", "bi-camera", "Snapshot"),
			"Ready" => ("info", "bi-play", "Bereit"),
			"Running" => ("ok", "bi-gear-wide-connected", "Läuft"),
			"Verifying" => ("info", "bi-clipboard-check", "Prüft Ergebnis"),
			_ => ("dim", "bi-dash", state)
		};

		public static (string Css, string Icon, string Text) EditorState(EditorDto? e) => e?.State switch {
			"Running" => ("ok", "bi-check-circle-fill", "Läuft"),
			"Starting" => ("info", "bi-hourglass-split", "Startet"),
			"NotRunning" => ("dim", "bi-power", "Nicht gestartet"),
			"Unresponsive" => ("danger", "bi-exclamation-triangle-fill", "Reagiert nicht"),
			"WrongProject" => ("danger", "bi-exclamation-triangle-fill", "Falsches Projekt"),
			null => ("dim", "bi-dash-circle", "Kein Editor"),
			_ => ("dim", "bi-question-circle", "Unbekannt")
		};

		public static (string Css, string Icon, string Text) Connection(OrchestratorConnection c) => c switch {
			OrchestratorConnection.Connected => ("ok", "bi-broadcast", "Verbunden"),
			OrchestratorConnection.Stale => ("warn", "bi-clock-history", "Veraltet"),
			OrchestratorConnection.Offline => ("danger", "bi-wifi-off", "Nicht erreichbar"),
			OrchestratorConnection.Disabled => ("dim", "bi-plug", "Nicht eingerichtet"),
			_ => ("dim", "bi-hourglass", "Verbinde …")
		};

		public static string JobType(string type) => type switch {
			"Build" => "C++-Build",
			"EditorRestart" => "Editor-Neustart",
			"ClaudeStart" => "Claude-Start",
			_ => type
		};

		public static string Provider(string provider) => provider switch {
			"claude-code" => "Claude Code (Hooks)",
			"claude-desktop" => "Claude Desktop",
			"codex" => "Codex",
			_ => "Sonstiger Agent"
		};

		/// <summary>"editor/barista-life/mcp" → "Editor · MCP-Kanal".</summary>
		public static string Resource(string r) {
			var parts = r.Split('/');
			return parts switch {
				["host", _, "maintenance"] => "PC · Wartungsfenster",
				["host", _, "cpp-build"] => "PC · C++-Buildslot",
				["editor", _, "lifecycle"] => "Editor · Lebenszyklus",
				["editor", _, "mcp"] => "Editor · MCP-Kanal",
				["project", _, "build-workspace"] => "Build-Workspace",
				["worktree", var w, "tree"] => $"Worktree {w}",
				["repo", _, "integration"] => "Integrationsbranch",
				["repo", _, "asset", ..] => "Asset " + string.Join('/', parts[3..]),
				_ => r
			};
		}
	}
}
