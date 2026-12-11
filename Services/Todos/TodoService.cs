using System.Text.Json;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Services.Todos {
	/// <summary>
	/// Hält die Oberfläche aktuell, wenn Agenten Listen per <c>xktodo</c> ändern (FileSystemWatcher), und schreibt
	/// <c>projects.json</c> (ID, Name, Repo-Pfad aller registrierten Projekte) ins To-do-Verzeichnis, damit das CLI
	/// Projekte auch ohne Web-Anmeldung und ohne laufenden PC kennt.
	/// </summary>
	public sealed class TodoService : IHostedService, IDisposable {
		private readonly OrchestratorProjection _projection;
		private readonly ILogger<TodoService> _log;
		private FileSystemWatcher? _watcher;
		private Timer? _debounce;
		private string? _lastIndex;

		public TodoService(TodoStore store, OrchestratorProjection projection, ILogger<TodoService> log) {
			Store = store;
			_projection = projection;
			_log = log;
			Store.Changed += _ => RaiseChanged();
		}

		public TodoStore Store { get; }

		/// <summary>Irgendeine Liste hat sich geändert (Web oder CLI).</summary>
		public event Action? Changed;

		private void RaiseChanged() => Changed?.Invoke();

		public Task StartAsync(CancellationToken cancellationToken) {
			try {
				Directory.CreateDirectory(Store.Root);
				_debounce = new Timer(_ => RaiseChanged());
				_watcher = new FileSystemWatcher(Store.Root, "*.md") {
					IncludeSubdirectories = true,
					NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName
				};
				FileSystemEventHandler h = (_, _) => _debounce.Change(300, Timeout.Infinite);
				_watcher.Created += h;
				_watcher.Changed += h;
				_watcher.Deleted += h;
				_watcher.Renamed += (_, _) => _debounce.Change(300, Timeout.Infinite);
				_watcher.EnableRaisingEvents = true;
			}
			catch (Exception ex) {
				_log.LogWarning(ex, "To-do-Verzeichnis kann nicht überwacht werden; Änderungen durch Agenten erscheinen erst nach Neuladen.");
			}
			_projection.Changed += WriteProjectIndex;
			WriteProjectIndex();
			return Task.CompletedTask;
		}

		private void WriteProjectIndex() {
			var projects = _projection.Latest?.Projects;
			if (projects is null || projects.Count == 0)
				return;
			try {
				var json = JsonSerializer.Serialize(
					projects.Where(p => TodoStore.IsValidId(p.Id)).Select(p => new { id = p.Id, name = p.Name, repoRoot = p.RepoRoot }),
					new JsonSerializerOptions { WriteIndented = true });
				if (json == _lastIndex)
					return;
				AtomicFile.WriteAllText(Path.Combine(Store.Root, "projects.json"), json + "\n");
				_lastIndex = json;
			}
			catch (Exception ex) {
				_log.LogWarning(ex, "projects.json für xktodo konnte nicht geschrieben werden.");
			}
		}

		public Task StopAsync(CancellationToken cancellationToken) {
			_projection.Changed -= WriteProjectIndex;
			if (_watcher is not null)
				_watcher.EnableRaisingEvents = false;
			return Task.CompletedTask;
		}

		public void Dispose() {
			_watcher?.Dispose();
			_debounce?.Dispose();
		}
	}
}
