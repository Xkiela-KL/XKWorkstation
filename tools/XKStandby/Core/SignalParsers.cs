using System.Text.Json;

namespace XKStandby.Core;

/// <summary>Liest die Ausgabe von <c>powercfg /requests</c> (deutsch oder englisch).</summary>
public static class PowerRequestsParser {
	/// <summary>Kategorien, die keine Arbeit bedeuten. Alle anderen (DISPLAY, SYSTEM, AWAYMODE, EXECUTION – auf Deutsch
	/// "AUSFÜHRUNG", je nach Codepage verstümmelt) halten den PC wach.</summary>
	private static readonly HashSet<string> Irrelevant = new(StringComparer.OrdinalIgnoreCase) { "PERFBOOST", "ACTIVELOCKSCREEN" };

	public static List<string> Parse(string text) {
		var result = new List<string>();
		string? section = null;
		string? pending = null;
		foreach (var raw in text.Split('\n')) {
			var line = raw.Trim();
			if (line.Length == 0)
				continue;
			// Abschnittsüberschrift: ein Wort in Großbuchstaben mit Doppelpunkt (Umlaute evtl. als Ersatzzeichen).
			if (line.EndsWith(':') && line.Length > 1 && !line.StartsWith('[') && !line.Contains(' ') && !line[..^1].Any(char.IsLower)) {
				Flush();
				section = line[..^1];
				continue;
			}
			if (section is null || Irrelevant.Contains(section))
				continue;
			if (line is "Keine." or "None.")
				continue;
			if (line.StartsWith('[')) {
				Flush();
				pending = $"{section}: {Shorten(line)}";
			} else if (pending is not null) {
				// Folgezeile = Begründung der Anwendung (z. B. "Audio wird wiedergegeben").
				pending += $" – {line}";
				Flush();
			}
		}
		Flush();
		return result.Distinct().ToList();

		void Flush() {
			if (pending is not null)
				result.Add(pending);
			pending = null;
		}
	}

	/// <summary>"[PROCESS] \Device\HarddiskVolume3\…\chrome.exe" → "[PROCESS] chrome.exe"; Treiber bleiben, wie sie sind.</summary>
	private static string Shorten(string line) {
		var close = line.IndexOf(']');
		if (close < 0)
			return line;
		var kind = line[..(close + 1)];
		var rest = line[(close + 1)..].Trim();
		if (!rest.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
			return line;
		var slash = rest.LastIndexOf('\\');
		return $"{kind} {(slash >= 0 && slash < rest.Length - 1 ? rest[(slash + 1)..] : rest)}";
	}
}

/// <summary>Erkennt laufende Codex-Runden an den Sitzungsdateien (~/.codex/sessions/**/rollout-*.jsonl).</summary>
public static class CodexActivity {
	/// <summary>Kürzlich geschrieben = arbeitet sicher.</summary>
	public static readonly TimeSpan RecentWrite = TimeSpan.FromMinutes(2);
	/// <summary>Eine offene Runde ohne Schreiben länger als das gilt als hängengeblieben (z. B. wartet auf eine Freigabe).</summary>
	public static readonly TimeSpan StaleTurn = TimeSpan.FromMinutes(30);

	/// <summary>Arbeitet die Sitzung? <paramref name="tail"/> = Ende der Datei.</summary>
	public static bool IsBusy(string tail, DateTimeOffset lastWrite, DateTimeOffset now) {
		var age = now - lastWrite;
		if (age < RecentWrite)
			return true;
		if (age > StaleTurn)
			return false;
		var started = tail.LastIndexOf("\"type\":\"task_started\"", StringComparison.Ordinal);
		var ended = Math.Max(tail.LastIndexOf("\"type\":\"task_complete\"", StringComparison.Ordinal),
			tail.LastIndexOf("\"type\":\"turn_aborted\"", StringComparison.Ordinal));
		return started > ended;
	}

	public static List<BusyReason> Scan(string sessionsRoot, DateTimeOffset now) {
		var busy = new List<BusyReason>();
		if (!Directory.Exists(sessionsRoot))
			return busy;
		var cutoff = now.UtcDateTime - StaleTurn - TimeSpan.FromMinutes(1);
		// Nur die Tagesordner von heute und gestern (UTC und lokal liegen höchstens einen Tag auseinander).
		var days = new[] { now.LocalDateTime.Date, now.LocalDateTime.Date.AddDays(-1) }
			.Select(d => Path.Combine(sessionsRoot, d.ToString("yyyy"), d.ToString("MM"), d.ToString("dd")))
			.Where(Directory.Exists);
		foreach (var file in days.SelectMany(d => Directory.EnumerateFiles(d, "rollout-*.jsonl"))) {
			var write = File.GetLastWriteTimeUtc(file);
			if (write < cutoff)
				continue;
			if (IsBusy(ReadTail(file, 64 * 1024), new DateTimeOffset(write, TimeSpan.Zero), now))
				busy.Add(new("Codex", $"Codex-Sitzung arbeitet ({Path.GetFileNameWithoutExtension(file)[8..Math.Min(27, Path.GetFileNameWithoutExtension(file).Length)]})"));
		}
		return busy;
	}

	private static string ReadTail(string file, int bytes) {
		using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		var length = (int)Math.Min(bytes, fs.Length);
		fs.Seek(-length, SeekOrigin.End);
		var buffer = new byte[length];
		fs.ReadExactly(buffer);
		return System.Text.Encoding.UTF8.GetString(buffer);
	}
}

/// <summary>Wertet den Snapshot von XKOrchestrator aus (Claude-Agents, Jobs, laufende Tool-Aufrufe).</summary>
public static class OrchestratorActivity {
	private static readonly HashSet<string> ActiveJobStates = new(StringComparer.Ordinal) {
		"Requested", "Validating", "Queued", "Snapshotting", "Ready", "Running", "Verifying", "CancelRequested"
	};

	public static List<BusyReason> FromSnapshot(JsonElement snapshot) {
		var busy = new List<BusyReason>();
		if (!snapshot.TryGetProperty("projects", out var projects) || projects.ValueKind != JsonValueKind.Array)
			throw new JsonException("Snapshot ohne Projekte");
		foreach (var p in projects.EnumerateArray()) {
			var project = Str(p, "name") ?? Str(p, "id") ?? "?";
			foreach (var a in Arr(p, "agents")) {
				var state = Str(a, "state");
				if (state is "Working" or "Silent" && Str(a, "waitKind") != "Permission")
					busy.Add(new("Claude", $"{project}: {Str(a, "topic") ?? Str(a, "name") ?? "Agent"} {(state == "Silent" ? "(still – evtl. noch am Rechnen)" : "arbeitet")}"));
			}
			foreach (var j in Arr(p, "jobs"))
				if (Str(j, "state") is { } s && ActiveJobStates.Contains(s))
					busy.Add(new("Claude", $"{project}: Job {Str(j, "type")} ({s})"));
			foreach (var l in Arr(p, "leases"))
				if (Str(l, "ownerKind") == "ToolCall" && Str(l, "state") == "Granted")
					busy.Add(new("Claude", $"{project}: Tool-Aufruf läuft ({Str(l, "purpose") ?? Str(l, "resource")})"));
		}
		return busy.Distinct().ToList();
	}

	private static string? Str(JsonElement e, string name) =>
		e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

	private static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
		e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
}
