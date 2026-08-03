using XKWorkstation.Models;

namespace XKWorkstation.Services {
	/// <summary>
	/// Gemeinsamer Live-Zustand der Workstation. Wird vom Statusmonitor geschrieben
	/// und von UI-Komponenten gelesen.
	/// </summary>
	public sealed class WorkstationState {
		public bool? IsOnline { get; private set; }
		public long? LatencyMs { get; private set; }
		public DateTimeOffset? OnlineSince { get; internal set; }
		public TransientState Transient { get; private set; }
		public DateTimeOffset? TransientSince { get; private set; }
		public RemoteInfo? RemoteInfo { get; internal set; }

		public event Action? Changed;

		public void SetStatus(bool online, long? latencyMs) {
			IsOnline = online;
			LatencyMs = online ? latencyMs : null;
			Notify();
		}

		public void SetTransient(TransientState state) {
			Transient = state;
			TransientSince = state == TransientState.None ? null : DateTimeOffset.Now;
			Notify();
		}

		public void Notify() => Changed?.Invoke();
	}
}
