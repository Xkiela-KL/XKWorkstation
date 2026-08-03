namespace XKWorkstation.Models {
	public sealed class ActionLogEntry {
		public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
		public string Title { get; set; } = "";
		public string? Detail { get; set; }
		public bool Success { get; set; } = true;

		/// <summary>true = automatisch erkanntes Ereignis (z. B. Statuswechsel), false = Benutzeraktion.</summary>
		public bool IsSystem { get; set; }
	}
}
