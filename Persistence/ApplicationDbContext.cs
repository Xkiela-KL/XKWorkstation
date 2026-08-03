using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace XKWorkstation.Persistence {
	/// <summary>EF-Core-Kontext für ASP.NET Core Identity (Benutzer, Rollen, Claims) in einer lokalen SQLite-Datenbank.</summary>
	public sealed class ApplicationDbContext : IdentityDbContext<ApplicationUser, IdentityRole, string> {
		public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }
	}
}
