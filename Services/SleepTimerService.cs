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
		private int _postponements;
		// Wird bei Start/Abbruch erhöht: ein während der Prüfung abgebrochener Timer darf nicht wieder aufleben.
		private int _generation;

		public const int MaxPostponements = 6;
		public static readonly TimeSpan PostponeBy = TimeSpan.FromMinutes(10);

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
				_postponements = 0;
				_generation++;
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
				_generation++;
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
			var generation = 0;
			lock (_lock) {
				if (ActiveAction is not null && EndsAt is not null && DateTimeOffset.Now >= EndsAt) {
					due = ActiveAction;
					generation = _generation;
					_timer?.Dispose();
					_timer = null;
					ActiveAction = null;
					EndsAt = null;
					TotalDuration = null;
				}
			}

			if (due is { } action) {
				_log.Add("Timer abgelaufen", $"{PowerControlService.DisplayName(action)} wird ausgeführt", isSystem: true);
				_ = Task.Run(() => RunDueAsync(action, generation));
			}
			Changed?.Invoke();
		}

		/// <summary>
		/// Meldet der Orchestrator laufende Arbeit, wird die Aktion verschoben statt erzwungen –
		/// höchstens <see cref="MaxPostponements"/>-mal, danach verfällt der Timer mit Protokolleintrag.
		/// </summary>
		private async Task RunDueAsync(PowerAction action, int generation) {
			var (outcome, message) = await _power.ExecuteAsync(action, "Timer");
			if (outcome != ActionOutcome.Blocked) {
				_postponements = 0;
				return;
			}
			if (++_postponements > MaxPostponements) {
				_postponements = 0;
				_log.Add("Timer verworfen", $"{PowerControlService.DisplayName(action)} nach {MaxPostponements} Verschiebungen nicht ausgeführt: {message}", success: false);
				return;
			}
			lock (_lock) {
				if (ActiveAction is not null || _generation != generation)
					return; // inzwischen neu gestellt oder abgebrochen
				ActiveAction = action;
				TotalDuration = PostponeBy;
				EndsAt = DateTimeOffset.Now + PostponeBy;
				_timer = new Timer(OnTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
			}
			_log.Add("Timer verschoben", $"{PowerControlService.DisplayName(action)} um {PostponeBy.TotalMinutes:0} Min. verschoben ({_postponements}/{MaxPostponements})", isSystem: true);
			Changed?.Invoke();
		}

		public void Dispose() => _timer?.Dispose();
	}
}
