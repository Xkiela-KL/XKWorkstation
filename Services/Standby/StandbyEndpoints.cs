using System.Security.Claims;
using XKWorkstation.Services.Push;

namespace XKWorkstation.Services.Standby {
	public sealed record SubscribeRequest(string Endpoint, PushKeys Keys, string? Device);
	public sealed record UnsubscribeRequest(string Endpoint);

	/// <summary>
	/// Web-Push-Anmeldung der Geräte und "Abbrechen" aus der Benachrichtigung. Nur Administratoren.
	/// Schutz gegen fremde Seiten: JSON-POST braucht einen CORS-Preflight, den diese App nie erlaubt; das Cookie ist SameSite=Lax.
	/// </summary>
	public static class StandbyEndpoints {
		public static void MapStandbyApi(this WebApplication app) {
			var api = app.MapGroup("/api").RequireAuthorization(p => p.RequireRole("Administrator"));

			api.MapGet("/push/public-key", (WebPushService push) => Results.Json(new { key = push.PublicKey }));

			api.MapPost("/push/subscribe", (SubscribeRequest req, WebPushService push, ClaimsPrincipal user) => {
				try {
					push.Subscribe(new PushSubscription(req.Endpoint, req.Keys, user.Identity?.Name, Device: req.Device?[..Math.Min(req.Device.Length, 80)]));
					return Results.Ok(new { subscribed = true });
				} catch (Exception ex) when (ex is ArgumentException or FormatException) {
					return Results.BadRequest(new { error = ex.Message });
				}
			});

			api.MapPost("/push/unsubscribe", (UnsubscribeRequest req, WebPushService push) =>
				Results.Ok(new { removed = push.Unsubscribe(req.Endpoint) }));

			api.MapPost("/push/test", async (WebPushService push, ClaimsPrincipal user) => {
				var sent = await push.SendToAllAsync(new PushMessage("XKWorkstation", $"Testbenachrichtigung von {user.Identity?.Name}", Tag: "xk-test", Url: "/"));
				return Results.Ok(new { sent });
			});

			api.MapPost("/standby/cancel", async (StandbyService standby, ClaimsPrincipal user) => {
				var error = await standby.CancelAsync($"{user.Identity?.Name ?? "unbekannt"} (Benachrichtigung)");
				return error is null ? Results.Ok(new { cancelled = true }) : Results.Json(new { error }, statusCode: 502);
			});
		}
	}
}
