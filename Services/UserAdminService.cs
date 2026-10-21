using Microsoft.AspNetCore.Identity;
using XKWorkstation.Persistence;
using XKWorkstation.Models;

namespace XKWorkstation.Services {
	/// <summary>Kapselt <see cref="UserManager{TUser}"/>/<see cref="RoleManager{TRole}"/>-Zugriffe für die Admin-Benutzerverwaltung.</summary>
	public sealed class UserAdminService {
		private readonly UserManager<ApplicationUser> _users;
		private readonly RoleManager<IdentityRole> _roles;

		public UserAdminService(UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles) {
			_users = users;
			_roles = roles;
		}

		public IReadOnlyList<string> AvailableRoles => IdentitySeeder.Roles;

		public async Task<IReadOnlyList<UserSummary>> GetUsersAsync() {
			var result = new List<UserSummary>();
			foreach (var user in _users.Users.OrderBy(u => u.UserName).ToList()) {
				var roles = await _users.GetRolesAsync(user);
				result.Add(new UserSummary(user.Id, user.UserName ?? "", user.Email ?? "", user.IsActive, user.CreatedAt, roles.ToList()));
			}
			return result;
		}

		public async Task<IdentityResult> CreateUserAsync(string userName, string email, string password, IEnumerable<string> roles) {
			var user = new ApplicationUser {
				UserName = userName,
				Email = email,
				EmailConfirmed = true,
				CreatedAt = DateTimeOffset.UtcNow,
				IsActive = true
			};

			var result = await _users.CreateAsync(user, password);
			if (!result.Succeeded)
				return result;

			foreach (var role in roles.Distinct()) {
				if (await _roles.RoleExistsAsync(role))
					await _users.AddToRoleAsync(user, role);
			}
			return result;
		}

		public async Task<IdentityResult> DeleteUserAsync(string userId) {
			var user = await _users.FindByIdAsync(userId);
			if (user is null)
				return IdentityResult.Failed(new IdentityError { Description = "Benutzer nicht gefunden." });

			if (await IsLastActiveAdministratorAsync(user))
				return IdentityResult.Failed(new IdentityError { Description = "Der letzte aktive Administrator kann nicht gelöscht werden." });

			return await _users.DeleteAsync(user);
		}

		public async Task<(bool Success, string? Error)> SetActiveAsync(string userId, bool isActive) {
			var user = await _users.FindByIdAsync(userId);
			if (user is null)
				return (false, "Benutzer nicht gefunden.");

			if (!isActive && await IsLastActiveAdministratorAsync(user))
				return (false, "Der letzte aktive Administrator kann nicht deaktiviert werden.");

			user.IsActive = isActive;
			await _users.UpdateAsync(user);
			return (true, null);
		}

		public async Task<IdentityResult> ResetPasswordAsync(string userId, string newPassword) {
			var user = await _users.FindByIdAsync(userId);
			if (user is null)
				return IdentityResult.Failed(new IdentityError { Description = "Benutzer nicht gefunden." });

			// ResetPasswordAsync validiert das neue Passwort gegen die Policy und schreibt den Hash erst
			// danach, atomar. Im Gegensatz zu Remove+AddPasswordAsync kann ein ungültiges neues Passwort
			// das Konto dadurch nicht mehr mit PasswordHash=NULL zurücklassen (siehe Issue #1).
			var token = await _users.GeneratePasswordResetTokenAsync(user);
			return await _users.ResetPasswordAsync(user, token, newPassword);
		}

		public async Task<IdentityResult> SetRolesAsync(string userId, IEnumerable<string> roles) {
			var user = await _users.FindByIdAsync(userId);
			if (user is null)
				return IdentityResult.Failed(new IdentityError { Description = "Benutzer nicht gefunden." });

			var newRoles = roles.Distinct().ToList();
			if (!newRoles.Contains("Administrator") && await IsLastActiveAdministratorAsync(user))
				return IdentityResult.Failed(new IdentityError { Description = "Der letzten Administrator-Rolle kann nicht entzogen werden." });

			var currentRoles = await _users.GetRolesAsync(user);
			var removeResult = await _users.RemoveFromRolesAsync(user, currentRoles);
			if (!removeResult.Succeeded)
				return removeResult;

			var addResult = await _users.AddToRolesAsync(user, newRoles);
			if (!addResult.Succeeded)
				return addResult;

			// Neuer Security-Stamp: bestehende Sitzungen des Benutzers werden beim nächsten Revalidieren
			// abgemeldet, damit entzogene Rollen nicht im alten Cookie weiterleben.
			return await _users.UpdateSecurityStampAsync(user);
		}

		private async Task<bool> IsLastActiveAdministratorAsync(ApplicationUser user) {
			if (!await _users.IsInRoleAsync(user, "Administrator"))
				return false;

			var admins = await _users.GetUsersInRoleAsync("Administrator");
			return admins.Count(a => a.IsActive && a.Id != user.Id) == 0;
		}
	}
}
