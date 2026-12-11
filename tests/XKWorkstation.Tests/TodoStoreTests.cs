using XKWorkstation.Services.Todos;

namespace XKWorkstation.Tests {
	public sealed class TodoStoreTests : IDisposable {
		private readonly string _dir = Path.Combine(Path.GetTempPath(), "xkws-todo-" + Guid.NewGuid().ToString("N"));
		private readonly TodoStore _store;

		public TodoStoreTests() => _store = new TodoStore(_dir);

		public void Dispose() {
			try { Directory.Delete(_dir, recursive: true); } catch { /* ignorieren */ }
		}

		[Fact]
		public void CreateAddToggleRoundTripsAsMarkdown() {
			var list = _store.CreateList("policegame", "Bugs & Ideen für Ölfässer");
			Assert.Equal("bugs-ideen-fuer-oelfaesser", list.Slug);

			_store.AddItem("policegame", list.Slug, "Kollision prüfen");
			_store.AddItem("policegame", list.Slug, "Licht\nreparieren");
			var after = _store.SetDone("policegame", list.Slug, 1, true, "Kollision prüfen");

			Assert.Equal(2, after.Items.Count);
			Assert.True(after.Items[0].Done);
			Assert.Equal("Licht reparieren", after.Items[1].Text);
			Assert.Equal(1, after.Open);
			var md = File.ReadAllText(Path.Combine(_dir, "policegame", list.Slug + ".md"));
			Assert.Equal("# Bugs & Ideen für Ölfässer\n\n- [x] Kollision prüfen\n- [ ] Licht reparieren\n", md);
		}

		[Fact]
		public void KeepsNotesAndHandEditedLines() {
			Directory.CreateDirectory(Path.Combine(_dir, "p"));
			File.WriteAllText(Path.Combine(_dir, "p", "plan.md"), "# Plan\r\n\r\nNotiz oben\r\n* [X] alt\r\n  - [ ] eingerückt\r\n\r\nNotiz unten\r\n");
			var l = _store.AddItem("p", "plan", "neu");
			Assert.Equal(["alt", "eingerückt", "neu"], l.Items.Select(i => i.Text));
			_store.RemoveDone("p", "plan");
			var md = File.ReadAllText(Path.Combine(_dir, "p", "plan.md"));
			Assert.Equal("# Plan\n\nNotiz oben\n  - [ ] eingerückt\n- [ ] neu\n\nNotiz unten\n", md);
		}

		[Fact]
		public void RejectsStaleItemReferenceAndBadIds() {
			var l = _store.CreateList("p", "A");
			_store.AddItem("p", l.Slug, "eins");
			Assert.Throws<InvalidOperationException>(() => _store.SetDone("p", l.Slug, 1, true, "anderer Text"));
			Assert.Throws<InvalidOperationException>(() => _store.RemoveItem("p", l.Slug, 5));
			Assert.Throws<ArgumentException>(() => _store.GetLists("../etc"));
			Assert.Throws<ArgumentException>(() => _store.Get("p", "..\\x"));
			Assert.Throws<ArgumentException>(() => _store.AddItem("p", l.Slug, "   "));
		}

		[Fact]
		public void DuplicateTitlesGetDistinctSlugsAndDeleteMovesToTrash() {
			var a = _store.CreateList("p", "Bugs");
			var b = _store.CreateList("p", "bugs");
			Assert.Equal("bugs-2", b.Slug);
			_store.RenameList("p", b.Slug, "Später");
			Assert.Equal("Später", _store.Get("p", b.Slug)!.Title);

			_store.DeleteList("p", a.Slug);
			Assert.Single(_store.GetLists("p"));
			Assert.Single(Directory.GetFiles(Path.Combine(_dir, ".deleted")));
			Assert.Equal(["p"], _store.ProjectsWithLists());
		}
	}
}
