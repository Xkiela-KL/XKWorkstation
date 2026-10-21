namespace XKWorkstation.Models {
	/// <summary>Ergebnis einer ferngesteuerten Aktion.</summary>
	public enum ActionOutcome {
		Success,
		Failed,

		/// <summary>
		/// Nicht feststellbar, ob der Befehl wirkte (z. B. Verbindung abgebrochen oder Zeitüberschreitung).
		/// Darf nie als Erfolg gewertet werden.
		/// </summary>
		Unknown,

		/// <summary>Nicht ausgeführt, weil die Sicherheitsprüfung (Orchestrator) laufende Arbeit meldet.</summary>
		Blocked
	}
}
