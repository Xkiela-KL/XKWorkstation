using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace XKWorkstation.Services.Todos {
	public sealed record TodoItem(int Number, string Text, bool Done);

	public sealed record TodoList(string ProjectId, string Slug, string Title, IReadOnlyList<TodoItem> Items, DateTimeOffset ModifiedUtc) {
		public int Open => Items.Count(i => !i.Done);
	}

	/// <summary>
	/// To-do-Listen pro Projekt als schlichte Markdown-Dateien: <c>&lt;root&gt;/&lt;projectId&gt;/&lt;slug&gt;.md</c>,
	/// erste Zeile <c># Titel</c>, Einträge <c>- [ ] Text</c> bzw. <c>- [x] Text</c>. Andere Zeilen (Notizen) bleiben erhalten.
	/// Dasselbe Format liest und schreibt das CLI <c>xktodo</c> (integrations/todo/xktodo.py), damit Claude und Codex
	/// ohne Web-Anmeldung an die Listen kommen. Schreibzugriffe sind über <c>&lt;root&gt;/.lock</c> mit dem CLI serialisiert.
	/// </summary>
	public sealed partial class TodoStore {
		public const int MaxTitleLength = 80;
		public const int MaxItemLength = 500;
		public const int MaxItemsPerList = 500;
		public const int MaxListsPerProject = 50;

		private readonly object _gate = new();

		public TodoStore(string root) {
			Root = Path.GetFullPath(root);
		}

		public string Root { get; }

		/// <summary>Wird nach jeder eigenen Änderung ausgelöst (Änderungen durch das CLI meldet <see cref="TodoService"/>).</summary>
		public event Action<string>? Changed;

		[GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.IgnoreCase)]
		private static partial Regex IdPattern();

		[GeneratedRegex(@"^\s*[-*]\s+\[([ xX])\]\s?(.*)$")]
		private static partial Regex ItemPattern();

		public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id) && !id.Contains("..");

		public static string Slugify(string title) {
			var s = title.Trim().ToLowerInvariant()
				.Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss");
			var normalized = s.Normalize(NormalizationForm.FormD);
			var sb = new StringBuilder();
			foreach (var c in normalized) {
				if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
					continue;
				sb.Append(c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-');
			}
			var slug = Regex.Replace(sb.ToString(), "-{2,}", "-").Trim('-');
			if (slug.Length > 40)
				slug = slug[..40].TrimEnd('-');
			return slug.Length == 0 ? "liste" : slug;
		}

		private string ProjectDir(string projectId) {
			if (!IsValidId(projectId))
				throw new ArgumentException("Ungültige Projekt-ID.", nameof(projectId));
			return Path.Combine(Root, projectId);
		}

		private string ListPath(string projectId, string slug) {
			if (!IsValidId(slug))
				throw new ArgumentException("Ungültiger Listenname.", nameof(slug));
			return Path.Combine(ProjectDir(projectId), slug + ".md");
		}

		public IReadOnlyList<TodoList> GetLists(string projectId) {
			var dir = ProjectDir(projectId);
			if (!Directory.Exists(dir))
				return [];
			return Directory.EnumerateFiles(dir, "*.md")
				.Select(f => Path.GetFileNameWithoutExtension(f))
				.Where(IsValidId)
				.Select(slug => Get(projectId, slug))
				.OfType<TodoList>()
				.OrderBy(l => l.Title, StringComparer.CurrentCultureIgnoreCase)
				.ToList();
		}

		/// <summary>Projekt-IDs, für die es mindestens eine Liste gibt.</summary>
		public IReadOnlyList<string> ProjectsWithLists() =>
			!Directory.Exists(Root) ? [] : Directory.EnumerateDirectories(Root)
				.Where(d => Directory.EnumerateFiles(d, "*.md").Any())
				.Select(Path.GetFileName).OfType<string>().Where(IsValidId)
				.Order(StringComparer.OrdinalIgnoreCase).ToList();

		public TodoList? Get(string projectId, string slug) {
			var path = ListPath(projectId, slug);
			if (!File.Exists(path))
				return null;
			var lines = ReadLines(path);
			return Parse(projectId, slug, lines, File.GetLastWriteTimeUtc(path));
		}

		public static TodoList Parse(string projectId, string slug, IReadOnlyList<string> lines, DateTime modifiedUtc) {
			var title = lines.FirstOrDefault(l => l.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim();
			var items = new List<TodoItem>();
			foreach (var line in lines) {
				var m = ItemPattern().Match(line);
				if (m.Success)
					items.Add(new TodoItem(items.Count + 1, m.Groups[2].Value.Trim(), m.Groups[1].Value != " "));
			}
			return new TodoList(projectId, slug, string.IsNullOrWhiteSpace(title) ? slug : title, items,
				new DateTimeOffset(DateTime.SpecifyKind(modifiedUtc, DateTimeKind.Utc)));
		}

		public TodoList CreateList(string projectId, string title) {
			title = CleanText(title, MaxTitleLength, "Titel");
			return Mutate(projectId, null, () => {
				var dir = ProjectDir(projectId);
				Directory.CreateDirectory(dir);
				if (Directory.EnumerateFiles(dir, "*.md").Count() >= MaxListsPerProject)
					throw new InvalidOperationException($"Höchstens {MaxListsPerProject} Listen pro Projekt.");
				var baseSlug = Slugify(title);
				var slug = baseSlug;
				for (var n = 2; File.Exists(ListPath(projectId, slug)); n++)
					slug = $"{baseSlug}-{n}";
				AtomicFile.WriteAllText(ListPath(projectId, slug), $"# {title}\n\n");
				return Get(projectId, slug)!;
			});
		}

		public TodoList RenameList(string projectId, string slug, string title) {
			title = CleanText(title, MaxTitleLength, "Titel");
			return Edit(projectId, slug, lines => {
				var idx = lines.FindIndex(l => l.StartsWith("# ", StringComparison.Ordinal));
				if (idx >= 0)
					lines[idx] = "# " + title;
				else
					lines.InsertRange(0, ["# " + title, ""]);
			});
		}

		/// <summary>Verschiebt die Liste nach <c>&lt;root&gt;/.deleted/</c> statt sie endgültig zu löschen.</summary>
		public void DeleteList(string projectId, string slug) {
			Mutate(projectId, slug, () => {
				var path = ListPath(projectId, slug);
				if (!File.Exists(path))
					throw new FileNotFoundException("Liste nicht gefunden.");
				var trash = Path.Combine(Root, ".deleted");
				Directory.CreateDirectory(trash);
				File.Move(path, Path.Combine(trash, $"{projectId}--{slug}--{DateTime.UtcNow:yyyyMMddHHmmss}.md"));
				return true;
			});
		}

		public TodoList AddItem(string projectId, string slug, string text) {
			text = CleanText(text, MaxItemLength, "Eintrag");
			return Edit(projectId, slug, lines => {
				if (lines.Count(l => ItemPattern().IsMatch(l)) >= MaxItemsPerList)
					throw new InvalidOperationException($"Höchstens {MaxItemsPerList} Einträge pro Liste.");
				var last = lines.FindLastIndex(l => ItemPattern().IsMatch(l));
				if (last >= 0) {
					lines.Insert(last + 1, "- [ ] " + text);
				}
				else {
					while (lines.Count > 0 && lines[^1].Length == 0)
						lines.RemoveAt(lines.Count - 1);
					lines.Add("");
					lines.Add("- [ ] " + text);
				}
			});
		}

		/// <summary>
		/// Ändert Eintrag Nummer <paramref name="number"/> (1-basiert). <paramref name="expectedText"/> schützt davor,
		/// dass zwischenzeitlich (z. B. durch einen Agenten) verschobene Einträge den falschen treffen.
		/// </summary>
		public TodoList SetDone(string projectId, string slug, int number, bool done, string? expectedText = null) =>
			EditItem(projectId, slug, number, expectedText, (lines, i, m) =>
				lines[i] = FormatItem(m, done ? "x" : " ", m.Groups[2].Value));

		public TodoList UpdateItem(string projectId, string slug, int number, string text, string? expectedText = null) {
			text = CleanText(text, MaxItemLength, "Eintrag");
			return EditItem(projectId, slug, number, expectedText, (lines, i, m) =>
				lines[i] = FormatItem(m, m.Groups[1].Value, text));
		}

		public TodoList RemoveItem(string projectId, string slug, int number, string? expectedText = null) =>
			EditItem(projectId, slug, number, expectedText, (lines, i, _) => lines.RemoveAt(i));

		public TodoList RemoveDone(string projectId, string slug) =>
			Edit(projectId, slug, lines => lines.RemoveAll(l => ItemPattern().Match(l) is { Success: true } m && m.Groups[1].Value != " "));

		private static string FormatItem(Match m, string mark, string text) {
			var indent = m.Value[..(m.Value.Length - m.Value.TrimStart().Length)];
			return $"{indent}- [{mark}] {text.Trim()}";
		}

		private TodoList EditItem(string projectId, string slug, int number, string? expectedText, Action<List<string>, int, Match> change) =>
			Edit(projectId, slug, lines => {
				var n = 0;
				for (var i = 0; i < lines.Count; i++) {
					var m = ItemPattern().Match(lines[i]);
					if (!m.Success || ++n != number)
						continue;
					if (expectedText is not null && m.Groups[2].Value.Trim() != expectedText.Trim())
						throw new InvalidOperationException("Die Liste wurde inzwischen geändert – bitte neu laden.");
					change(lines, i, m);
					return;
				}
				throw new InvalidOperationException($"Eintrag {number} gibt es nicht.");
			});

		private TodoList Edit(string projectId, string slug, Action<List<string>> change) =>
			Mutate(projectId, slug, () => {
				var path = ListPath(projectId, slug);
				if (!File.Exists(path))
					throw new FileNotFoundException("Liste nicht gefunden.");
				var lines = ReadLines(path).ToList();
				change(lines);
				AtomicFile.WriteAllText(path, string.Join('\n', lines).TrimEnd('\n') + "\n");
				return Get(projectId, slug)!;
			});

		private T Mutate<T>(string projectId, string? slug, Func<T> action) {
			T result;
			lock (_gate) {
				Directory.CreateDirectory(Root);
				using (AcquireFileLock())
					result = action();
			}
			Changed?.Invoke(projectId);
			return result;
		}

		/// <summary>Gemeinsame Sperre mit dem Python-CLI (flock auf Linux, FileShare.None in .NET).</summary>
		private IDisposable AcquireFileLock() {
			var lockPath = Path.Combine(Root, ".lock");
			for (var attempt = 0; ; attempt++) {
				try {
					return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
				}
				catch (IOException) when (attempt < 50) {
					Thread.Sleep(20);
				}
			}
		}

		private static List<string> ReadLines(string path) {
			var lines = File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n").Split('\n').ToList();
			if (lines.Count > 0 && lines[^1].Length == 0)
				lines.RemoveAt(lines.Count - 1);
			return lines;
		}

		private static string CleanText(string? text, int max, string what) {
			var t = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
			if (t.Length == 0)
				throw new ArgumentException($"{what} darf nicht leer sein.");
			if (t.Length > max)
				throw new ArgumentException($"{what} ist zu lang (höchstens {max} Zeichen).");
			return t;
		}
	}
}
