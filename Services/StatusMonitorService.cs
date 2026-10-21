using System.Net.NetworkInformation;
using System.Text.Json;
using XKWorkstation.Models;

namespace XKWorkstation.Services {
	/// <summary>
	/// Hintergrunddienst: pingt die Workstation zyklisch, verfolgt Online-Zeiträume
	/// (für die Energie-Statistik) und löst den täglichen Energiesparplan aus.
	/// </summary>
	public sealed class StatusMonitorService : BackgroundService {
		private static readonly TimeSpan TransientTimeout = TimeSpan.FromMinutes(3);
		private static readonly TimeSpan DailyTriggerWindow = TimeSpan.FromMinutes(10);
		private static readonly TimeSpan DailyRetryWindow = TimeSpan.FromHours(3);
		private static readonly TimeSpan DailyRetryInterval = TimeSpan.FromMinutes(10);

		private volatile bool _dailyRunning;
		private DateOnly? _dailyDeferredDate;
		private DateTimeOffset? _dailyRetryAfter;

		private readonly SettingsService _settings;
		private readonly WorkstationState _state;
		private readonly ActionLogService _log;
		private readonly PowerControlService _power;
		private readonly ILogger<StatusMonitorService> _logger;

		private readonly string _file;
		private readonly object _lock = new();
		private readonly MonitorPersistState _persist;

		private int _failStreak;
		private int _pollsSinceSave;

		public StatusMonitorService(
			SettingsService settings,
			WorkstationState state,
			ActionLogService log,
			PowerControlService power,
			ILogger<StatusMonitorService> logger) {
			_settings = settings;
			_state = state;
			_log = log;
			_power = power;
			_logger = logger;

			_file = Path.Combine(settings.DataDirectory, "monitor.json");
			_persist = LoadPersistState();
		}

		private MonitorPersistState LoadPersistState() {
			try {
				if (File.Exists(_file)) {
					var loaded = JsonSerializer.Deserialize<MonitorPersistState>(File.ReadAllText(_file), SettingsService.JsonOptions);
					if (loaded is not null) {
						// Nach Absturz/Neustart: offene Sitzung mit letztem Lebenszeichen schließen.
						foreach (var session in loaded.Sessions.Where(s => s.End is null))
							session.End = session.LastSeen;
						return loaded;
					}
				}
			}
			catch (Exception ex) {
				_logger.LogWarning(ex, "Monitor-Daten konnten nicht geladen werden.");
			}
			return new MonitorPersistState();
		}

		private void SavePersistState() {
			lock (_lock) {
				try {
					// Nur die letzten 30 Tage aufbewahren.
					var cutoff = DateTimeOffset.Now.AddDays(-30);
					_persist.Sessions.RemoveAll(s => (s.End ?? s.LastSeen) < cutoff);
					AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(_persist, SettingsService.JsonOptions));
				}
				catch (Exception ex) {
					_logger.LogWarning(ex, "Monitor-Daten konnten nicht gespeichert werden.");
				}
			}
		}

		protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
			// Kurz warten, bis die App vollständig hochgefahren ist.
			try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); } catch { return; }

			while (!stoppingToken.IsCancellationRequested) {
				try {
					await PollOnceAsync();
				}
				catch (Exception ex) {
					_logger.LogError(ex, "Fehler im Statusmonitor.");
				}

				var interval = Math.Clamp(_settings.Current.PollIntervalSeconds, 2, 120);
				try { await Task.Delay(TimeSpan.FromSeconds(interval), stoppingToken); }
				catch (OperationCanceledException) { break; }
			}

			CloseOpenSession(DateTimeOffset.Now);
			SavePersistState();
		}

		private async Task PollOnceAsync() {
			var host = _settings.Current.Host;
			if (string.IsNullOrWhiteSpace(host))
				return;

			var wasOnline = _state.IsOnline;
			bool online;
			long? latency = null;

			try {
				using var ping = new Ping();
				var reply = await ping.SendPingAsync(host, 1500);
				online = reply.Status == IPStatus.Success;
				if (online)
					latency = reply.RoundtripTime;
			}
			catch {
				online = false;
			}

			// Entprellen: erst nach 2 Fehlversuchen als offline werten.
			if (!online) {
				_failStreak++;
				if (_failStreak < 2 && wasOnline == true)
					return;
			}
			else {
				_failStreak = 0;
			}

			var now = DateTimeOffset.Now;

			if (online && wasOnline != true)
				HandleWentOnline(now, wasOnline);
			else if (!online && wasOnline == true)
				HandleWentOffline(now);
			else if (online)
				TouchOpenSession(now);

			HandleTransientTimeout(now);
			_state.SetStatus(online, latency);

			if (online)
				CheckDailySleep(now);

			if (++_pollsSinceSave >= 60) {
				_pollsSinceSave = 0;
				SavePersistState();
			}
		}

		private void HandleWentOnline(DateTimeOffset now, bool? wasOnline) {
			lock (_lock) {
				_persist.Sessions.Add(new UptimeSession { Start = now, LastSeen = now });
			}
			_state.OnlineSince = now;
			if (_state.Transient == TransientState.Waking)
				_state.SetTransient(TransientState.None);
			if (wasOnline is not null)
				_log.Add("Workstation ist online", isSystem: true);
			SavePersistState();

			// Systeminfos kurz nach dem Start abfragen (SSH braucht nach dem Boot etwas).
			_ = Task.Run(async () => {
				await Task.Delay(TimeSpan.FromSeconds(20));
				if (_state.IsOnline == true) {
					try { await _power.QueryInfoAsync(); } catch { /* ignorieren */ }
				}
			});
		}

		private void HandleWentOffline(DateTimeOffset now) {
			CloseOpenSession(now);
			_state.OnlineSince = null;
			_state.RemoteInfo = null;
			if (_state.Transient == TransientState.Stopping)
				_state.SetTransient(TransientState.None);
			_log.Add("Workstation ist offline", isSystem: true);
			SavePersistState();
		}

		private void TouchOpenSession(DateTimeOffset now) {
			lock (_lock) {
				var open = _persist.Sessions.LastOrDefault(s => s.End is null);
				if (open is not null)
					open.LastSeen = now;
			}
		}

		private void CloseOpenSession(DateTimeOffset now) {
			lock (_lock) {
				var open = _persist.Sessions.LastOrDefault(s => s.End is null);
				if (open is not null) {
					open.LastSeen = now;
					open.End = now;
				}
			}
		}

		private void HandleTransientTimeout(DateTimeOffset now) {
			if (_state.Transient != TransientState.None
				&& _state.TransientSince is { } since
				&& now - since > TransientTimeout) {
				_state.SetTransient(TransientState.None);
			}
		}

		private void CheckDailySleep(DateTimeOffset now) {
			var s = _settings.Current;
			if (!s.DailySleepEnabled)
				return;

			var today = DateOnly.FromDateTime(now.LocalDateTime);
			if (_persist.LastAutoSleepDate == today)
				return;

			var scheduled = now.LocalDateTime.Date + s.DailySleepTime.ToTimeSpan();
			// Erstauslösung im Fenster; wurde wegen laufender Arbeit verschoben, weitere Versuche bis zum Ende der Nachfrist.
			var windowEnd = scheduled + (_dailyDeferredDate == today ? DailyRetryWindow : DailyTriggerWindow);
			if (now.LocalDateTime < scheduled || now.LocalDateTime > windowEnd)
				return;
			if (_dailyRunning || (_dailyRetryAfter is { } retry && now < retry))
				return;

			_dailyRunning = true;
			var first = _dailyDeferredDate != today;
			if (first)
				_log.Add("Energiesparplan", $"Täglicher Zeitplan ({s.DailySleepTime:HH\\:mm} Uhr) ausgelöst: {PowerControlService.DisplayName(s.DailySleepAction)}", isSystem: true);
			_ = Task.Run(async () => {
				try {
					var (outcome, _) = await _power.ExecuteAsync(s.DailySleepAction, "Energiesparplan");
					if (outcome == ActionOutcome.Blocked) {
						// Laufende Arbeit: später erneut prüfen, nicht erzwingen.
						_dailyDeferredDate = today;
						_dailyRetryAfter = DateTimeOffset.Now + DailyRetryInterval;
						return;
					}
					lock (_lock) {
						_persist.LastAutoSleepDate = today;
					}
					SavePersistState();
				}
				finally {
					_dailyRunning = false;
				}
			});
		}

		/// <summary>Online-Stunden pro Tag für die letzten <paramref name="days"/> Tage (älteste zuerst).</summary>
		public IReadOnlyList<DayStat> GetDayStats(int days) {
			var now = DateTimeOffset.Now;
			List<UptimeSession> sessions;
			lock (_lock) {
				sessions = _persist.Sessions.Select(s => new UptimeSession {
					Start = s.Start,
					LastSeen = s.LastSeen,
					End = s.End
				}).ToList();
			}

			var result = new List<DayStat>(days);
			for (var offset = days - 1; offset >= 0; offset--) {
				var day = DateOnly.FromDateTime(now.LocalDateTime.Date.AddDays(-offset));
				var dayStart = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue));
				var dayEnd = dayStart.AddDays(1);

				double hours = 0;
				foreach (var session in sessions) {
					var start = session.Start;
					var end = session.End ?? now;
					var overlapStart = start > dayStart ? start : dayStart;
					var overlapEnd = end < dayEnd ? end : dayEnd;
					if (overlapEnd > overlapStart)
						hours += (overlapEnd - overlapStart).TotalHours;
				}
				result.Add(new DayStat(day, Math.Min(hours, 24)));
			}
			return result;
		}
	}
}
