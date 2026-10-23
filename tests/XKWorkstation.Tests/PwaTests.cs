using System.Text.Json;
using System.Text.RegularExpressions;
using XKWorkstation.Pwa;

namespace XKWorkstation.Tests {
	public class PwaTests {
		// ── Precache-Auswahl ─────────────────────────────────────────────

		[Fact]
		public void Precache_TakesFingerprintedShellAndPlainOfflineFiles() {
			var files = PwaEndpoints.SelectPrecache([
				("app.css", null),
				("app.v1r7558z1b.css", "app.css"),
				("app.v1r7558z1b.css.br", "app.css"),
				("app.v1r7558z1b.css.gz", "app.css"),
				("XKWorkstation.q9fgqka7lq.styles.css", "XKWorkstation.styles.css"),
				("_framework/blazor.web.f7fxoh55ae.js", "_framework/blazor.web.js"),
				("lib/bootstrap/dist/css/bootstrap.grid.abcdefghij.css", "lib/bootstrap/dist/css/bootstrap.grid.css"),
				("lib/bootstrap/dist/css/bootstrap.grid.css", null),
				("offline.html", null),
				("offline.abcdefghij.html", "offline.html"),
				("icons/icon-192.png", null),
				("favicon.png", null),
			]);

			Assert.Equal([
				"/XKWorkstation.q9fgqka7lq.styles.css",
				"/_framework/blazor.web.f7fxoh55ae.js",
				"/app.v1r7558z1b.css",
				"/favicon.png",
				"/icons/icon-192.png",
				"/offline.html",
			], files);
		}

		[Fact]
		public void Build_VersionChangesWithEveryDeployment() {
			var a = PwaEndpoints.Build(["/app.a.css"], "core", "build-1");
			var b = PwaEndpoints.Build(["/app.a.css"], "core", "build-2");
			var c = PwaEndpoints.Build(["/app.b.css"], "core", "build-1");

			Assert.NotEqual(Version(a), Version(b));
			Assert.NotEqual(Version(a), Version(c));
			Assert.Contains("const PRECACHE = [\"/app.a.css\"];", a);
			Assert.EndsWith("core", a);
		}

		private static string Version(string script) => script.Split('\n')[1];

		// ── Worker: nichts Dynamisches oder Anmelderelevantes anfassen ───

		[Theory]
		[InlineData("_blazor")]
		[InlineData("api")]
		[InlineData("login")]
		[InlineData("logout")]
		[InlineData("konto")]
		[InlineData(@"service-worker\.js")]
		public void Worker_BypassesDynamicAndAuthPaths(string segment) {
			var bypass = PwaEndpoints.CoreScript.Split('\n').Single(l => l.StartsWith("const BYPASS = ", StringComparison.Ordinal));
			Assert.Matches($"[(|]{Regex.Escape(segment)}[)|]", bypass);
		}

		[Fact]
		public void Worker_OnlyHandlesGetAndNeverCachesPages() {
			var core = PwaEndpoints.CoreScript;
			Assert.Contains("if (request.method !== \"GET\") return;", core);
			Assert.Contains("const VERSION", PwaEndpoints.Build([], core, ""));
			// Seiten gehen nur ans Netz: der einzige cache.put-Pfad für Laufzeitdateien prüft auf Nicht-HTML.
			Assert.Contains("!isHtml(response)", core);
		}

		// ── Manifest ─────────────────────────────────────────────────────

		[Fact]
		public void Manifest_IsInstallable() {
			var root = RepoRoot();
			using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "wwwroot", "manifest.webmanifest")));
			var m = doc.RootElement;

			Assert.Equal("XKWorkstation", m.GetProperty("name").GetString());
			Assert.Equal("de", m.GetProperty("lang").GetString());
			Assert.Equal("standalone", m.GetProperty("display").GetString());
			Assert.Equal("/", m.GetProperty("start_url").GetString());
			Assert.Equal("/", m.GetProperty("scope").GetString());

			var icons = m.GetProperty("icons").EnumerateArray().ToList();
			foreach (var size in new[] { "192x192", "512x512" }) {
				Assert.Contains(icons, i => i.GetProperty("sizes").GetString() == size && i.GetProperty("purpose").GetString() == "any");
				Assert.Contains(icons, i => i.GetProperty("sizes").GetString() == size && i.GetProperty("purpose").GetString() == "maskable");
			}
			var referenced = icons.Select(i => i.GetProperty("src").GetString()!)
				.Concat(m.GetProperty("shortcuts").EnumerateArray().SelectMany(s => s.GetProperty("icons").EnumerateArray()).Select(i => i.GetProperty("src").GetString()!));
			foreach (var src in referenced)
				Assert.True(File.Exists(Path.Combine(root, "wwwroot", src.TrimStart('/'))), $"Icon fehlt: {src}");
		}

		[Fact]
		public void Manifest_ShortcutsPointToRealPages() {
			var root = RepoRoot();
			using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "wwwroot", "manifest.webmanifest")));
			var pages = Directory.EnumerateFiles(Path.Combine(root, "Components"), "*.razor", SearchOption.AllDirectories)
				.SelectMany(File.ReadLines)
				.Where(l => l.StartsWith("@page \"", StringComparison.Ordinal))
				.Select(l => l.Split('"')[1])
				.ToHashSet();

			foreach (var shortcut in doc.RootElement.GetProperty("shortcuts").EnumerateArray())
				Assert.Contains(shortcut.GetProperty("url").GetString(), pages);
		}

		private static string RepoRoot() {
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "XKWorkstation.csproj"))) dir = dir.Parent;
			return dir?.FullName ?? throw new InvalidOperationException("Repo-Wurzel nicht gefunden.");
		}
	}
}
