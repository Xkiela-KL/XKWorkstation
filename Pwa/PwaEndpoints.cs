using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.StaticAssets;

namespace XKWorkstation.Pwa {
	/// <summary>
	/// Liefert den Service Worker unter /service-worker.js aus. Der Skriptkopf enthält die App-Version und die Liste der
	/// vorab zu cachenden Shell-Dateien (fingerprinted URLs aus dem Static-Asset-Manifest). Jedes Deployment ergibt so
	/// einen Byte-anderen Worker - genau das bringt Browser dazu, das Update zu installieren.
	/// </summary>
	public static class PwaEndpoints {
		public const string ScriptPath = "/service-worker.js";

		// Die App-Shell, die jede Seite lädt (App.razor). Diese Dateien werden in der fingerprinted Variante gecacht,
		// so wie @Assets[...] sie referenziert.
		private static readonly HashSet<string> ShellAssets = new(StringComparer.Ordinal) {
			"app.css",
			"css/pwa.css",
			"js/pwa.js",
			"XKWorkstation.styles.css",
			"lib/bootstrap/dist/css/bootstrap.min.css",
			"lib/bootstrap/dist/js/bootstrap.bundle.min.js",
			"_content/Blazor.Bootstrap/blazor.bootstrap.css",
			"_content/Blazor.Bootstrap/blazor.bootstrap.js",
			"_framework/blazor.web.js",
			"Components/Layout/ReconnectModal.razor.js",
		};

		private static readonly string[] Skip = [".gz", ".br", ".map"];

		private static readonly Lazy<string> Core = new(() => {
			using var stream = typeof(PwaEndpoints).Assembly.GetManifestResourceStream("service-worker.js")
				?? throw new InvalidOperationException("Eingebetteter Service Worker fehlt.");
			using var reader = new StreamReader(stream, Encoding.UTF8);
			return reader.ReadToEnd();
		});

		/// <summary>Worker-Logik ohne den generierten Kopf.</summary>
		public static string CoreScript => Core.Value;

		private static string? _script;

		public static void MapPwa(this IEndpointRouteBuilder app) {
			app.MapGet(ScriptPath, (HttpContext http, EndpointDataSource endpoints) => {
				// Nie aus einem HTTP-Cache (Browser, Cloudflare) - sonst sieht der Browser neue Versionen nicht.
				http.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
				http.Response.Headers["Service-Worker-Allowed"] = "/";
				return Results.Text(_script ??= Build(endpoints), "text/javascript; charset=utf-8");
			}).AllowAnonymous().ExcludeFromDescription();
		}

		public static IReadOnlyList<string> PrecacheList(EndpointDataSource endpoints) =>
			SelectPrecache(endpoints.Endpoints
				.Select(e => e.Metadata.GetMetadata<StaticAssetDescriptor>())
				.Where(d => d is not null)
				.Select(d => (d!.Route, d.Properties.FirstOrDefault(p => p.Name == "label")?.Value)));

		/// <summary>
		/// Wählt aus allen statischen Assets (Route, Label = Originalname bei fingerprinted Routen) die Offline-Shell:
		/// offline.html, Favicon und Icons unter ihrem festen Namen, die Shell-Dateien in ihrer fingerprinted Variante.
		/// </summary>
		public static IReadOnlyList<string> SelectPrecache(IEnumerable<(string Route, string? Label)> assets) =>
			assets
				.Where(a => !Skip.Any(s => a.Route.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
				.Where(a => {
					// Fingerprinted Routen (app.v1r7558z1b.css, XKWorkstation.q9fgqka7lq.styles.css) tragen ihren Originalnamen als Label.
					var fingerprinted = a.Label is not null && a.Label != a.Route;
					var name = a.Label ?? a.Route;
					return fingerprinted ? ShellAssets.Contains(name) : IsPlainShellFile(a.Route);
				})
				.Select(a => "/" + a.Route.TrimStart('/'))
				.Distinct(StringComparer.Ordinal)
				.Order(StringComparer.Ordinal)
				.ToList();

		private static bool IsPlainShellFile(string route) =>
			route is "offline.html" or "favicon.png" or "manifest.webmanifest"
			|| (route.StartsWith("icons/", StringComparison.Ordinal) && route.EndsWith(".png", StringComparison.Ordinal));

		public static string Build(IReadOnlyList<string> files, string core, string build) {
			var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', files) + core + build)))[..16].ToLowerInvariant();
			return $"// Pro Deployment generiert.\nconst VERSION = \"{hash}\";\nconst PRECACHE = {JsonSerializer.Serialize(files)};\n\n{core}";
		}

		private static string Build(EndpointDataSource endpoints) =>
			Build(PrecacheList(endpoints), Core.Value, Assembly.GetEntryAssembly()?.ManifestModule.ModuleVersionId.ToString() ?? "");
	}
}
