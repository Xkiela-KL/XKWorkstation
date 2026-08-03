namespace XKWorkstation.Models {
	/// <summary>Schreibgeschützte Sicht auf einen Identity-Benutzer für die Admin-Benutzerverwaltung.</summary>
	public sealed record UserSummary(
		string Id,
		string UserName,
		string Email,
		bool IsActive,
		DateTimeOffset CreatedAt,
		IReadOnlyList<string> Roles);
}
