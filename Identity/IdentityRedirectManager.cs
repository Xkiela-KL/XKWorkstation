using XKWorkstation.Services.Validation;

namespace XKWorkstation.Identity {
	/// <summary>
	/// Führt einen echten HTTP-Redirect aus einer statisch gerenderten Identity-Komponente (z. B. Login) aus.
	/// Muss aufgerufen werden, während die Response noch nicht gesendet wurde (statisches SSR, kein Interactive-Circuit).
	/// </summary>
	public sealed class IdentityRedirectManager(IHttpContextAccessor httpContextAccessor) {
		public void RedirectTo(string? uri) {
			var context = httpContextAccessor.HttpContext
				?? throw new InvalidOperationException($"{nameof(IdentityRedirectManager)} kann nur während des statischen Renderns verwendet werden.");

			// Nur lokale Ziele zulassen (kein offener Redirect über ?ReturnUrl=https://…), sonst zur Startseite.
			context.Response.Redirect(InputValidators.LocalUrlOrRoot(uri));
		}
	}
}
