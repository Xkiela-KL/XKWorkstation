using XKWorkstation.Models;

namespace XKWorkstation.Services {
	/// <summary>
	/// Countdown-Timer: führt nach Ablauf eine Energiespar-Aktion aus
	/// (z. B. "Ruhemodus in 30 Minuten").
	/// </summary>
	public sealed class SleepTimerService : IDisposable {
		private readonly PowerControlService _power;
		private readonly ActionLogService _log;
		private readonly object _lock = new();
		private Timer? _timer;

		public PowerAction? ActiveAction { get; private set; }
		public DateTimeOffset? EndsAt { get; private set; }
		public TimeSpan? TotalDuration { get; private set; }

		public TimeSpan? Remaining {
			get {
				var end = EndsAt;
				if (end is null)
					return null;
				var remaining = end.Value - DateTimeOffset.Now;
				return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
			}
		}

		public bool IsActive => ActiveAction is not null;

		public event Action? Changed;

		public SleepTimerService(PowerControlService power, ActionLogService log) {
			_power = power;
			_log = log;
		}

		public void Start(PowerAction action, int minutes) {
			if (minutes <= 0)
				return;
			lock (_lock) {
				_timer?.Dispose();
				ActiveAction = action;
				TotalDuration = TimeSpan.FromMinutes(minutes);
				EndsAt = DateTimeOffset.Now + TotalDuration.Value;
				_timer = new Timer(OnTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
			}
			_log.Add("Timer gestellt", $"{PowerControlService.DisplayName(action)} um {EndsAt:HH:mm} Uhr (in {minutes} Min.)");
			Changed?.Invoke();
		}

		public void Cancel(bool silent = false) {
			bool wasActive;
			lock (_lock) {
				wasActive = ActiveAction is not null;
				_timer?.Dispose();
				_timer = null;
				ActiveAction = null;
				EndsAt = null;
				TotalDuration = null;
			}
			if (wasActive && !silent)
				_log.Add("Timer abgebrochen");
			Changed?.Invoke();
		}

		private void OnTick(object? state) {
			PowerAction? due = null;
			lock (_lock) {
				if (ActiveAction is not null && EndsAt is not null && DateTimeOffset.Now >= EndsAt) {
					due = ActiveAction;
					_timer?.Dispose();
					_timer = null;
					ActiveAction = null;
					EndsAt = null;
					TotalDuration = null;
				}
			}

			if (due is { } action) {
				_log.Add("Timer abgelaufen", $"{PowerControlService.DisplayName(action)} wird ausgeführt", isSystem: true);
				_ = Task.Run(() => _power.ExecuteAsync(action, "Timer"));
			}
			Changed?.Invoke();
		}

		public void Dispose() => _timer?.Dispose();
	}
}
