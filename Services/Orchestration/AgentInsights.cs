using System.Text.RegularExpressions;
using XKWorkstation.Models.Orchestration;

namespace XKWorkstation.Services.Orchestration {
	public enum ChecklistState { Done, Active, Open }

	public sealed record ChecklistItem(string Text, ChecklistState State);

	public sealed record Checklist(string? Title, IReadOnlyList<ChecklistItem> Items) {
		public int Done => Items.Count(i => i.State == ChecklistState.Done);
		public int Percent => Items.Count == 0 ? 0 : (int)Math.Round(100.0 * Done / Items.Count);
	}

	public sealed record IssueLink(int Number, string? Url);

	/// <summary>Aufbereitung der Agent-Daten für die Anzeige: Checkliste aus Statusmeldung, Issue-Nummern, Git-Zuordnung.</summary>
	public static partial class AgentInsights {
		/// <summary>
		/// Statusmeldung → Titel + Punkte. Erkennt ✓/✔/☑/[x] (erledigt), ▶/→/⏳/[~] (in Arbeit), ○/☐/[ ]/-/•/* (offen).
		/// Die erste Zeile ohne Markierung ist der Titel.
		/// </summary>
		public static Checklist? ParseChecklist(string? text) {
			if (string.IsNullOrWhiteSpace(text))
				return null;
			string? title = null;
			var items = new List<ChecklistItem>();
			foreach (var raw in text.Replace("\r", "").Split('\n')) {
				var line = raw.Replace("**", "").Trim();
				if (line.Length == 0)
					continue;
				var (state, itemText) = Classify(line);
				if (state is null) {
					if (title is null && items.Count == 0)
						title = line.TrimStart('#', ' ');
					continue;
				}
				if (itemText.Length > 0)
					items.Add(new ChecklistItem(itemText, state.Value));
			}
			return title is null && items.Count == 0 ? null : new Checklist(title, items);
		}

		private static (ChecklistState? State, string Text) Classify(string line) {
			string[] done = ["✓", "✔", "☑", "[x]", "[X]", "✅"];
			string[] active = ["▶", "→", "⏳", "[~]", "►", "🔄"];
			string[] open = ["○", "☐", "[ ]", "◯", "- ", "• ", "* "];
			foreach (var m in done)
				if (line.StartsWith(m, StringComparison.Ordinal))
					return (ChecklistState.Done, line[m.Length..].Trim());
			foreach (var m in active)
				if (line.StartsWith(m, StringComparison.Ordinal))
					return (ChecklistState.Active, line[m.Length..].Trim());
			foreach (var m in open)
				if (line.StartsWith(m, StringComparison.Ordinal))
					return (ChecklistState.Open, line[m.Length..].Trim());
			return (null, line);
		}

		/// <summary>Issue-/PR-Nummern (#123) aus Titel, Status, Branch und Zusammenfassungen, mit Link, falls Vorlage bekannt.</summary>
		public static IReadOnlyList<IssueLink> Issues(AgentDto a, string? branch, string? template) {
			var text = string.Join(' ', new[] { a.Topic, a.StatusText, a.AppStatus, a.WaitSummary, branch }.Where(s => s is not null));
			var numbers = IssueRegex().Matches(text).Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
			// Branches wie feat/156-... oder fix/queue-149
			if (branch is not null)
				foreach (Match m in BranchNumberRegex().Matches(branch))
					numbers.Add(int.Parse(m.Groups[1].Value));
			return numbers.Where(n => n is > 0 and < 100000).OrderBy(n => n)
				.Select(n => new IssueLink(n, template is null ? null : string.Format(System.Globalization.CultureInfo.InvariantCulture, template, n))).ToList();
		}

		public static WorktreeGitDto? GitFor(ProjectSnapshot p, string? worktreeId) =>
			p.Git?.Worktrees.FirstOrDefault(w => w.WorktreeId == (worktreeId ?? "main"));

		public static string CategoryLabel(string c) => c switch {
			"Asset" => "Assets", "Cpp" => "C++", "Config" => "Config", _ => "Sonstige"
		};

		public static string ModelLabel(AgentDto a) {
			var parts = new List<string>();
			if (a.Model is { Length: > 0 } m)
				parts.Add(m.Replace("-", " ").Replace("opus", "Opus").Replace("sonnet", "Sonnet").Replace("haiku", "Haiku").Replace("fable", "Fable"));
			if (a.Effort is { Length: > 0 } e)
				parts.Add(e);
			if (a.Turns is { } t)
				parts.Add($"{t} Runden");
			return string.Join(" · ", parts);
		}

		[GeneratedRegex(@"#(\d{1,5})\b")]
		private static partial Regex IssueRegex();

		[GeneratedRegex(@"(?:^|[/\-_])(\d{2,5})(?=[\-_]|$)")]
		private static partial Regex BranchNumberRegex();
	}
}
