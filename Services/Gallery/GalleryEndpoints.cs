namespace XKWorkstation.Services.Gallery {
	/// <summary>
	/// Feature-Demo-Galerie (~/demo-gallery, eigener Dienst auf Port 8099) hinter dem Login. Nur Administratoren.
	/// Seite und Clip-Liste kommen vom Galerie-Dienst, die Clips direkt von der Platte, weil er keine Range-Anfragen kann (iOS-Video).
	/// </summary>
	public static class GalleryEndpoints {
		private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

		public static void MapGallery(this WebApplication app) {
			var upstream = app.Configuration["Gallery:Url"] ?? "http://127.0.0.1:8099";
			var clips = Path.GetFullPath(app.Configuration["Gallery:Clips"] ?? "/home/xkiela/demo-gallery/clips");
			var group = app.MapGroup("").RequireAuthorization(p => p.RequireRole("Administrator"));

			group.MapGet("/galerie", () => Proxy(upstream + "/", "text/html; charset=utf-8"));
			group.MapGet("/clips.json", () => Proxy(upstream + "/clips.json", "application/json"));
			group.MapGet("/clips/{name}/{file}", (string name, string file) => {
				var type = Path.GetExtension(file) switch { ".mp4" => "video/mp4", ".gif" => "image/gif", _ => null };
				var path = Path.GetFullPath(Path.Combine(clips, name, file));
				return type is not null && path.StartsWith(clips + Path.DirectorySeparatorChar) && File.Exists(path)
					? Results.File(path, type, lastModified: File.GetLastWriteTimeUtc(path), enableRangeProcessing: true)
					: Results.NotFound();
			});
		}

		private static async Task<IResult> Proxy(string url, string contentType) {
			try {
				return Results.Bytes(await Http.GetByteArrayAsync(url), contentType);
			} catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) {
				return Results.Problem("Galerie-Dienst nicht erreichbar.", statusCode: 502);
			}
		}
	}
}
