using Microsoft.AspNetCore.Identity;

namespace XKWorkstation.Persistence {
	/// <summary>Identity-Benutzer mit den zusätzlichen Feldern, die XKWorkstation für die Kontoverwaltung braucht.</summary>
	public sealed class ApplicationUser : IdentityUser {
		public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

		/// <summary>Deaktivierte Konten dürfen sich nicht anmelden und werden aus laufenden Circuits abgemeldet.</summary>
		public bool IsActive { get; set; } = true;
	}
}
