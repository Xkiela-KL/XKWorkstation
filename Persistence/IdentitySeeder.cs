using Microsoft.AspNetCore.Identity;

namespace XKWorkstation.Persistence {
	/// <summary>Rollen- und Administrator-Konto-Seeding beim ersten Start der Anwendung.</summary>
	public static class IdentitySeeder {
		public static readonly string[] Roles = ["Administrator", "Operator", "User"];

		public static async Task SeedAsync(IServiceProvider services, IConfiguration configuration, ILogger logger) {
			var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
			foreach (var role in Roles) {
				if (!await roleManager.RoleExistsAsync(role))
					await roleManager.CreateAsync(new IdentityRole(role));
			}

			var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
			if ((await userManager.GetUsersInRoleAsync("Administrator")).Count > 0) {
				logger.LogInformation("Administrator-Konto vorhanden, überspringe Seeding.");
				return;
			}

			var username = configuration["AdminSeed:Username"];
			var email = configuration["AdminSeed:Email"];
			var password = configuration["AdminSeed:Password"];

			if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password)) {
				logger.LogWarning(
					"Kein Administrator-Konto vorhanden und AdminSeed:Username/Email/Password nicht vollständig konfiguriert. " +
					"Setze die Umgebungsvariablen AdminSeed__Username, AdminSeed__Email und AdminSeed__Password und starte die Anwendung neu.");
				return;
			}

			var admin = new ApplicationUser {
				UserName = username,
				Email = email,
				EmailConfirmed = true,
				CreatedAt = DateTimeOffset.UtcNow,
				IsActive = true
			};

			var result = await userManager.CreateAsync(admin, password);
			if (!result.Succeeded) {
				logger.LogError(
					"Administrator-Konto konnte nicht angelegt werden: {Errors}",
					string.Join("; ", result.Errors.Select(e => e.Description)));
				return;
			}

			await userManager.AddToRoleAsync(admin, "Administrator");
			logger.LogInformation("Administrator-Konto {Username} wurde angelegt.", username);
		}
	}
}
