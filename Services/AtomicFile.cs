using System.Text;

namespace XKWorkstation.Services {
	/// <summary>
	/// Schreibt Dateien atomar: erst in eine temporäre Datei im selben Verzeichnis, dann per Umbenennen
	/// über das Original. Ein Absturz oder Stromausfall mitten im Schreiben hinterlässt so nie eine halbe Datei.
	/// </summary>
	public static class AtomicFile {
		private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

		public static void WriteAllText(string path, string contents) {
			var fullPath = Path.GetFullPath(path);
			var directory = Path.GetDirectoryName(fullPath) ?? ".";
			var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

			try {
				using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
					var bytes = Utf8NoBom.GetBytes(contents);
					stream.Write(bytes, 0, bytes.Length);
					stream.Flush(flushToDisk: true);
				}
				File.Move(tempPath, fullPath, overwrite: true);
			}
			catch {
				try { File.Delete(tempPath); } catch { /* ignorieren */ }
				throw;
			}
		}
	}
}
