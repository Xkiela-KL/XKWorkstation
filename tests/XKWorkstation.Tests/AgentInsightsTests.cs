using XKWorkstation.Models.Orchestration;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Tests {
	public sealed class AgentInsightsTests {
		[Fact]
		public void ParsesRealStatusChecklist() {
			var c = AgentInsights.ParseChecklist("Kunde bleibt nach Sitz-/Konsum-Montage stehen (#156)\n\n✓ Fix committet (7bff14c7, 3c45cf1d), Build grün\n✓ Nebenbefund Passanten gefixt (51b8983f)\n**✓ Status und Testliste gepostet**\n○ Xkiela testet")!;
			Assert.Equal("Kunde bleibt nach Sitz-/Konsum-Montage stehen (#156)", c.Title);
			Assert.Equal(4, c.Items.Count);
			Assert.Equal(3, c.Done);
			Assert.Equal(75, c.Percent);
			Assert.Equal(ChecklistState.Open, c.Items[^1].State);
		}

		[Fact]
		public void ParsesTodoWriteChecklist() {
			var c = AgentInsights.ParseChecklist("Aufgabenliste\n✓ Ursache finden\n▶ Fix bauen\n○ Testliste")!;
			Assert.Equal([ChecklistState.Done, ChecklistState.Active, ChecklistState.Open], c.Items.Select(i => i.State));
		}

		[Fact]
		public void FindsIssuesInTextAndBranch() {
			var a = new AgentDto { Topic = "Kundin verlässt Café (#157)", StatusText = "siehe #156 und #157" };
			var issues = AgentInsights.Issues(a, "feat/146-smartphone", "https://gitea.example/o/r/issues/{0}");
			Assert.Equal([146, 156, 157], issues.Select(i => i.Number));
			Assert.Equal("https://gitea.example/o/r/issues/157", issues[^1].Url);
			Assert.Empty(AgentInsights.Issues(new AgentDto(), "pkg/main-20261018", null));
		}

		[Fact]
		public void EmptyStatusGivesNoChecklist() => Assert.Null(AgentInsights.ParseChecklist("  "));
	}
}
