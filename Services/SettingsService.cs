using System.Text.Json;
using System.Text.Json.Serialization;
using XKWorkstation.Models;

namespace XKWorkstation.Services {
	public sealed class SettingsService {
		internal static readonly JsonSerializerOptions JsonOptions = new() {
			WriteIndented = true,
			Converters = { new JsonStringEnumConverter() }
		};

		private readonly string _file;
		private readonly object _lock = new();
		private readonly ILogger<SettingsService> _logger;

		public WorkstationSettings Current { get; private set; }
		public string DataDirectory { get; }

		public event Action? Changed;

		public SettingsService(IHostEnvironment env, ILogger<SettingsService> logger) {
			_logger = logger;
			DataDirectory = Path.Combine(env.ContentRootPath, "data");
			Directory.CreateDirectory(DataDirectory);
			_file = Path.Combine(DataDirectory, "settings.json");
			Current = Load();
		}

		private WorkstationSettings Load() {
			try {
				if (File.Exists(_file)) {
					var json = File.ReadAllText(_file);
					var loaded = JsonSerializer.Deserialize<WorkstationSettings>(json, JsonOptions);
					if (loaded is not null)
						return loaded;
				}
			}
			catch (Exception ex) {
				_logger.LogWarning(ex, "Einstellungen konnten nicht geladen werden, verwende Standardwerte.");
			}
			return new WorkstationSettings();
		}

		public void Save(WorkstationSettings settings) {
			lock (_lock) {
				Current = settings;
				try {
					AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(settings, JsonOptions));
				}
				catch (Exception ex) {
					_logger.LogError(ex, "Einstellungen konnten nicht gespeichert werden.");
				}
			}
			Changed?.Invoke();
		}

		/// <summary>Tiefe Kopie für Formular-Bearbeitung.</summary>
		public WorkstationSettings Clone() {
			var json = JsonSerializer.Serialize(Current, JsonOptions);
			return JsonSerializer.Deserialize<WorkstationSettings>(json, JsonOptions) ?? new WorkstationSettings();
		}
	}
}
