using XKWorkstation.Models.Orchestration;

namespace XKWorkstation.Services.Orchestration {
	/// <summary>Bereiche des Lagebilds in Anzeigereihenfolge.</summary>
	/// <summary>
	/// NeedsYou (rot): Frage, Erlaubnis, Fehler, Absturz – braucht sofort eine Reaktion.
	/// AwaitsFinish (blau): Test/Abnahme oder fertig zur Durchsicht.
	/// </summary>
	public enum AgentZone { NeedsYou, Editor, Cpp, Build, WaitBuild, WaitEditor, AwaitsFinish, Other, Unclear, Resting }

	public sealed record PlacedAgent(
		AgentDto Agent,
		AgentZone Zone,
		string Label,
		string Where,
		string? Detail,
		DateTimeOffset? Since,
		bool BlocksRestart,
		bool BlocksBuild);

	public sealed record RestartStatus(JobDto Job, IReadOnlyList<PlacedAgent> BlockedBy);

	public sealed record AgentMapModel(
		IReadOnlyList<PlacedAgent> Agents,
		RestartStatus? Restart,
		JobDto? RunningBuild,
		int QueuedBuilds,
		int EndedRecently);

	/// <summary>
	/// Ordnet jeden Agent genau einem Bereich zu – aus Lease-Lage (wer hält/wartet worauf) und dem zuletzt
	/// erkannten Arbeitsbereich. Wartezustände haben Vorrang, weil sie das sind, was aufgelöst werden muss.
	/// </summary>
	public static class AgentPlacement {
		/// <summary>So lange gilt ein erkannter Arbeitsbereich als aktuell.</summary>
		public static readonly TimeSpan AreaFreshness = TimeSpan.FromMinutes(5);

		public static AgentMapModel Compute(ProjectSnapshot p, IReadOnlyList<LeaseDto> hostLeases, DateTimeOffset now) {
			var leases = p.Leases.Concat(hostLeases).DistinctBy(l => l.Id).ToList();
			var restartJob = p.Jobs.FirstOrDefault(j => j.Type == "EditorRestart" && j.IsActive && j.State is not "Blocked");
			var restartWaiting = restartJob?.State is "Queued";
			var buildJobs = p.Jobs.Where(j => j.Type == "Build" && j.IsActive).ToList();
			var runningBuild = buildJobs.FirstOrDefault(j => j.State is "Snapshotting" or "Ready" or "Running" or "Verifying");
			var buildWaiting = buildJobs.Any(j => j.State == "Queued");

			var placed = new List<PlacedAgent>();
			foreach (var a in p.Agents.Where(a => a.State is "Working" or "Waiting" or "Silent" or "Registered" || IsRecentCrash(a, now))) {
				var mine = leases.Where(l => l.OwnerId.StartsWith(a.Id + "|", StringComparison.Ordinal)).ToList();
				var held = mine.Where(l => l.State is "Granted" or "Suspect").ToList();
				var queued = mine.Where(l => l.State == "Queued").ToList();
				var holdsEditor = held.Any(l => l.Resource.StartsWith("editor/", StringComparison.Ordinal));
				var holdsBuild = held.Any(l => l.Resource.EndsWith("/cpp-build", StringComparison.Ordinal));
				var freshArea = a.ActivityUtc is { } t && now - t < AreaFreshness ? a.Activity : null;

				var zone = a.State switch {
					"Crashed" => AgentZone.NeedsYou,
					_ when a.WaitKind == "Permission" => AgentZone.NeedsYou,
					"Registered" or "Silent" => AgentZone.Unclear,
					_ when queued.Any(l => l.Resource.EndsWith("/cpp-build", StringComparison.Ordinal)) => AgentZone.WaitBuild,
					_ when queued.Any(l => l.Resource.StartsWith("editor/", StringComparison.Ordinal)) => AgentZone.WaitEditor,
					"Waiting" when a.WaitKind is "Question" or "Problem" => AgentZone.NeedsYou,
					"Waiting" => IsSettled(a) ? AgentZone.Resting : AgentZone.AwaitsFinish,
					_ when holdsBuild || freshArea == "Build" && a.CurrentTool is not null => AgentZone.Build,
					_ when holdsEditor || freshArea == "Editor" => AgentZone.Editor,
					_ when freshArea == "Cpp" => AgentZone.Cpp,
					_ => AgentZone.Other
				};
				placed.Add(new PlacedAgent(a, zone, a.Topic ?? ShortLabel(a, p), a.WorktreeId ?? "main", DetailFor(zone, a, queued, leases, p),
					zone is AgentZone.WaitBuild or AgentZone.WaitEditor ? queued.Min(l => (DateTimeOffset?)l.RequestedUtc)
						: zone is AgentZone.NeedsYou or AgentZone.AwaitsFinish ? a.WaitUtc ?? a.EndedUtc ?? a.LastEventUtc : a.ActivityUtc ?? a.LastEventUtc,
					BlocksRestart: restartWaiting && holdsEditor,
					BlocksBuild: buildWaiting && holdsBuild));
			}

			var restart = restartJob is null ? null : new RestartStatus(restartJob, placed.Where(x => x.BlocksRestart).ToList());
			return new AgentMapModel(placed, restart, runningBuild, buildJobs.Count(j => j.State == "Queued"),
				p.Agents.Count(a => a.State is "Ended" or "Crashed"));
		}

		/// <summary>Kurzname für die Figur: Worktree (oder "main"); bei mehreren Sessions im selben Worktree mit Kennung.</summary>
		private static string ShortLabel(AgentDto a, ProjectSnapshot p) {
			if (a.Manual)
				return a.Name;
			var wt = a.WorktreeId ?? "main";
			var same = p.Agents.Count(o => (o.WorktreeId ?? "main") == wt && o.State is "Working" or "Waiting" or "Silent");
			return same > 1 ? $"{wt} ·{a.SessionId[..Math.Min(4, a.SessionId.Length)]}" : wt;
		}

		private static string? DetailFor(AgentZone zone, AgentDto a, List<LeaseDto> queued, List<LeaseDto> all, ProjectSnapshot p) {
			switch (zone) {
				case AgentZone.WaitBuild:
				case AgentZone.WaitEditor:
					// Wer blockiert? Halter derselben Ressource (Job oder anderer Agent).
					var res = queued.Select(l => l.Resource).ToHashSet();
					var holder = all.FirstOrDefault(l => res.Contains(l.Resource) && l.State is "Granted" or "Suspect" or "Quarantined"
						&& !l.OwnerId.StartsWith(a.Id + "|", StringComparison.Ordinal));
					if (holder is null)
						return "wartet in der Reihe";
					if (holder.OwnerKind == "Job")
						return holder.Purpose.StartsWith("EditorRestart") ? "wegen Editor-Neustart" : holder.Purpose.StartsWith("Build") ? "wegen Build-Job" : holder.Purpose;
					var other = p.Agents.FirstOrDefault(o => holder.OwnerId.StartsWith(o.Id + "|", StringComparison.Ordinal));
					return other is null ? "wegen anderem Aufruf" : $"wegen {other.WorktreeId ?? "main"}";
				case AgentZone.NeedsYou:
				case AgentZone.AwaitsFinish:
					return WaitLabel(a);
				case AgentZone.Unclear:
					return a.State == "Registered" ? "manuell, unbeobachtet" : "keine Meldung seit Längerem";
				case AgentZone.Other:
					return "plant, liest, Git …";
				default:
					return a.ActivityDetail;
			}
		}

		/// <summary>
		/// Erledigt: ausdrücklich quittiert (gilt bis zur nächsten beendeten Runde) oder – bei „fertig, drüberschauen“ –
		/// nach der letzten Antwort in der App angesehen. Testbitten brauchen eine Quittung oder Antwort.
		/// </summary>
		private static readonly string[] ClosedMarkers = ["thread closed", "thread resolved", "thread geschlossen", "thread erledigt"];

		public static bool IsSettled(AgentDto a) {
			var waitSince = a.WaitUtc ?? a.LastEventUtc;
			if (a.AckUtc is { } ack && (waitSince is null || ack >= waitSince))
				return true;
			// Der Agent meldet selbst, dass der Thread geschlossen ist.
			if (a.AppStatus is { } app && ClosedMarkers.Any(m => app.Contains(m, StringComparison.OrdinalIgnoreCase)))
				return true;
			return a.WaitKind is null or "Review" && a.SeenUtc is { } seen && waitSince is { } w && seen > w;
		}

		private static bool IsRecentCrash(AgentDto a, DateTimeOffset now) =>
			a.State == "Crashed" && a.EndedUtc is { } e && now - e < TimeSpan.FromHours(1);

		/// <summary>Kurzbezeichnung der Wartesorte.</summary>
		public static string WaitLabel(AgentDto a) => a.State == "Crashed" ? "abgestürzt" : a.WaitKind switch {
			"Question" => "hat eine Frage",
			"Permission" => "braucht Erlaubnis",
			"Problem" => "Fehler / blockiert",
			"Test" => "bitte testen",
			_ => "fertig – drüberschauen"
		};

		public static string WaitIcon(AgentDto a) => a.State == "Crashed" ? "bi-x-octagon" : a.WaitKind switch {
			"Question" => "bi-question-lg",
			"Permission" => "bi-shield-lock",
			"Problem" => "bi-exclamation-lg",
			"Test" => "bi-clipboard-check",
			_ => "bi-eye"
		};

		public static (string Title, string Icon, string Hint) Describe(AgentZone z) => z switch {
			AgentZone.Editor => ("Im Editor", "bi-controller", "arbeitet über MCP im Unreal-Editor"),
			AgentZone.Cpp => ("C++", "bi-braces", "liest/ändert C++-Quellen"),
			AgentZone.Build => ("Baut", "bi-hammer", "kompiliert gerade"),
			AgentZone.WaitBuild => ("Wartet auf Build", "bi-hourglass-split", "Buildslot belegt"),
			AgentZone.WaitEditor => ("Wartet auf Editor", "bi-hourglass-split", "Neustart oder exklusive Editor-Aktion läuft"),
			AgentZone.NeedsYou => ("Braucht dich jetzt", "bi-exclamation-octagon-fill", "keine offenen Fragen, Fehler oder Erlaubnisse"),
			AgentZone.AwaitsFinish => ("Wartet auf Abschluss", "bi-flag-fill", "nichts zum Testen oder Durchsehen"),
			AgentZone.Other => ("Arbeitet", "bi-lightning-charge", "sonstige Arbeit"),
			AgentZone.Resting => ("Ruht", "bi-moon", "erledigt, bis zur nächsten Runde"),
			_ => ("Unklar", "bi-question-circle", "ohne aktuelle Meldung")
		};
	}
}
