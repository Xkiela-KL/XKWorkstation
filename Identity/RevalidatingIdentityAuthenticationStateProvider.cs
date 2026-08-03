using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using XKWorkstation.Persistence;

namespace XKWorkstation.Identity {
	/// <summary>
	/// Prüft in regelmäßigen Abständen, ob der Sicherheitsstempel und der <see cref="ApplicationUser.IsActive"/>-Status
	/// eines bereits verbundenen Blazor-Circuits noch gültig sind, damit ein deaktiviertes Konto sofort abgemeldet wird
	/// statt erst beim nächsten Cookie-Ablauf.
	/// </summary>
	public sealed class RevalidatingIdentityAuthenticationStateProvider : RevalidatingServerAuthenticationStateProvider {
		private readonly IServiceScopeFactory _scopeFactory;
		private readonly IdentityOptions _options;

		public RevalidatingIdentityAuthenticationStateProvider(
			ILoggerFactory loggerFactory,
			IServiceScopeFactory scopeFactory,
			IOptions<IdentityOptions> optionsAccessor)
			: base(loggerFactory) {
			_scopeFactory = scopeFactory;
			_options = optionsAccessor.Value;
		}

		protected override TimeSpan RevalidationInterval => TimeSpan.FromSeconds(30);

		protected override async Task<bool> ValidateAuthenticationStateAsync(
			AuthenticationState authenticationState, CancellationToken cancellationToken) {
			await using var scope = _scopeFactory.CreateAsyncScope();
			var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
			return await ValidateUserAsync(userManager, authenticationState.User);
		}

		private async Task<bool> ValidateUserAsync(UserManager<ApplicationUser> userManager, ClaimsPrincipal principal) {
			var user = await userManager.GetUserAsync(principal);
			if (user is null || !user.IsActive)
				return false;

			if (!userManager.SupportsUserSecurityStamp)
				return true;

			var principalStamp = principal.FindFirstValue(_options.ClaimsIdentity.SecurityStampClaimType);
			var userStamp = await userManager.GetSecurityStampAsync(user);
			return principalStamp == userStamp;
		}
	}
}
