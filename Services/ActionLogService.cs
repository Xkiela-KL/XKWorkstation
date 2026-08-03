using System.Text.Json;
using XKWorkstation.Models;

namespace XKWorkstation.Services {
	public sealed class ActionLogService {
		private const int MaxEntries = 300;

		private readonly string _file;
		private readonly object _lock = new();
		private readonly List<ActionLogEntry> _entries = new();
		private readonly ILogger<ActionLogService> _logger;

		public event Action? Changed;

		public ActionLogService(SettingsService settings, ILogger<ActionLogService> logger) {
			_logger = logger;
			_file = Path.Combine(settings.DataDirectory, "actionlog.json");
			try {
				if (File.Exists(_file)) {
					var loaded = JsonSerializer.Deserialize<List<ActionLogEntry>>(File.ReadAllText(_file), SettingsService.JsonOptions);
					if (loaded is not null)
						_entries = loaded;
				}
			}
			catch (Exception ex) {
				_logger.LogWarning(ex, "Aktivitätsprotokoll konnte nicht geladen werden.");
			}
		}

		public IReadOnlyList<ActionLogEntry> Snapshot() {
			lock (_lock) {
				return _entries.ToList();
			}
		}

		public void Add(string title, string? detail = null, bool success = true, bool isSystem = false) {
			lock (_lock) {
				_entries.Insert(0, new ActionLogEntry {
					Timestamp = DateTimeOffset.Now,
					Title = title,
					Detail = detail,
					Success = success,
					IsSystem = isSystem
				});
				if (_entries.Count > MaxEntries)
					_entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
				try {
					File.WriteAllText(_file, JsonSerializer.Serialize(_entries, SettingsService.JsonOptions));
				}
				catch (Exception ex) {
					_logger.LogWarning(ex, "Aktivitätsprotokoll konnte nicht gespeichert werden.");
				}
			}
			Changed?.Invoke();
		}

		public void Clear() {
			lock (_lock) {
				_entries.Clear();
				try {
					File.WriteAllText(_file, "[]");
				}
				catch { /* ignorieren */ }
			}
			Changed?.Invoke();
		}
	}
}
