using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using XKWorkstation.Persistence;

namespace XKWorkstation.Identity {
	/// <summary>
	/// Erweitert den Standard-<see cref="SignInManager{TUser}"/> um eine Prüfung von <see cref="ApplicationUser.IsActive"/>,
	/// damit deaktivierte Konten sich nicht mehr anmelden können.
	/// </summary>
	public sealed class ApplicationSignInManager : SignInManager<ApplicationUser> {
		public ApplicationSignInManager(
			UserManager<ApplicationUser> userManager,
			IHttpContextAccessor contextAccessor,
			IUserClaimsPrincipalFactory<ApplicationUser> claimsFactory,
			IOptions<IdentityOptions> optionsAccessor,
			ILogger<SignInManager<ApplicationUser>> logger,
			IAuthenticationSchemeProvider schemes,
			IUserConfirmation<ApplicationUser> confirmation)
			: base(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation) { }

		public override async Task<bool> CanSignInAsync(ApplicationUser user) =>
			user.IsActive && await base.CanSignInAsync(user);
	}
}
