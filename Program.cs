using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using XKWorkstation.Components;
using XKWorkstation.Persistence;
using XKWorkstation.Identity;
using XKWorkstation.Pwa;
using XKWorkstation.Services;
using XKWorkstation.Services.Orchestration;
using XKWorkstation.Services.Codex;
using XKWorkstation.Services.Todos;

namespace XKWorkstation {
	public class Program {
		public static async Task Main(string[] args) {
			var culture = new CultureInfo("de-DE");
			CultureInfo.DefaultThreadCurrentCulture = culture;
			CultureInfo.DefaultThreadCurrentUICulture = culture;

			var builder = WebApplication.CreateBuilder(args);

			// Add services to the container.
			builder.Services.AddRazorComponents()
				.AddInteractiveServerComponents();
			builder.Services.AddBlazorBootstrap();

			builder.Services.AddHttpContextAccessor();
			builder.Services.AddCascadingAuthenticationState();

			builder.Services.AddDbContext<ApplicationDbContext>(options =>
				options.UseSqlite($"Data Source={Path.Combine(builder.Environment.ContentRootPath, "data", "workstation.db")}"));

			// Tailscale Funnel terminiert TLS und proxyt lokal auf diesen Prozess - ohne das würde
			// Kestrel jede Anfrage für "unverschlüsselt" halten (falscher HTTPS-Redirect-Loop, falsches Secure-Cookie-Flag).
			builder.Services.Configure<ForwardedHeadersOptions>(options => {
				options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
				options.KnownProxies.Add(IPAddress.Loopback);
				options.KnownProxies.Add(IPAddress.IPv6Loopback);
			});

			builder.Services.AddAuthentication(options => {
					options.DefaultScheme = IdentityConstants.ApplicationScheme;
					options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
				})
				.AddIdentityCookies();

			builder.Services.AddIdentityCore<ApplicationUser>(options => {
					options.Password.RequiredLength = 8;
					options.Password.RequireNonAlphanumeric = false;
					options.Password.RequireUppercase = true;
					options.Password.RequireLowercase = true;
					options.Password.RequireDigit = true;
					options.Password.RequiredUniqueChars = 4;
					options.Lockout.MaxFailedAccessAttempts = 5;
					options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
					options.User.RequireUniqueEmail = true;
				})
				.AddRoles<IdentityRole>()
				.AddEntityFrameworkStores<ApplicationDbContext>()
				.AddSignInManager<ApplicationSignInManager>()
				.AddDefaultTokenProviders();

			builder.Services.ConfigureApplicationCookie(options => {
				options.LoginPath = "/login";
				options.AccessDeniedPath = "/access-denied";
				options.ExpireTimeSpan = TimeSpan.FromDays(14);
				options.SlidingExpiration = true;
				options.Cookie.Name = "XKWorkstation.Auth";
				// SameAsRequest statt Always: der Dienst bleibt zusätzlich per http://<pi-lan-ip>:5000 im LAN erreichbar.
				// Hinter Cloudflare Tunnel/Tailscale Funnel meldet ForwardedHeaders das Schema bereits korrekt als https,
				// wodurch das Cookie dort ohnehin Secure gesetzt wird.
				options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
				options.Cookie.SameSite = SameSiteMode.Lax;
			});

			builder.Services.AddAuthorization(options => {
				options.FallbackPolicy = new AuthorizationPolicyBuilder()
					.RequireAuthenticatedUser()
					.Build();
			});

			builder.Services.AddScoped<AuthenticationStateProvider, RevalidatingIdentityAuthenticationStateProvider>();
			builder.Services.AddScoped<IdentityRedirectManager>();
			builder.Services.AddScoped<UserAdminService>();
			builder.Services.AddSingleton<HostPowerService>();

			builder.Services.AddSingleton<SettingsService>();
			builder.Services.AddSingleton<WorkstationState>();
			builder.Services.AddSingleton<ActionLogService>();
			builder.Services.AddSingleton<WakeOnLanService>();
			builder.Services.AddSingleton<RemoteCommandService>();
			builder.Services.AddSingleton<PowerControlService>();
			builder.Services.AddSingleton<ClaudeRcService>();
			builder.Services.AddSingleton<PortfolioStatsService>();
			builder.Services.AddSingleton<StoriesStatsService>();
			builder.Services.AddSingleton<SleepTimerService>();
			builder.Services.AddSingleton<StatusMonitorService>();
			builder.Services.AddHostedService(sp => sp.GetRequiredService<StatusMonitorService>());
			builder.Services.AddOrchestration(builder.Configuration);
builder.Services.AddSingleton<XKWorkstation.Services.Push.WebPushService>();
			builder.Services.AddSingleton<XKWorkstation.Services.Standby.StandbyService>();
			builder.Services.AddHostedService(sp => sp.GetRequiredService<XKWorkstation.Services.Standby.StandbyService>());
builder.Services.AddSingleton<WakeScheduleService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WakeScheduleService>());
			// To-do-Listen pro Projekt: Markdown unter data/todos, für Agenten per CLI xktodo erreichbar.
			builder.Services.AddSingleton(sp => new TodoStore(builder.Configuration["Todos:Root"]
				?? Path.Combine(builder.Environment.ContentRootPath, "data", "todos")));
			builder.Services.AddSingleton<TodoService>();
			builder.Services.AddHostedService(sp => sp.GetRequiredService<TodoService>());
			builder.Services.AddSingleton<ICodexBackend, CodexBackend>();
			builder.Services.AddHostedService<CodexBridgeService>();
			builder.Services.AddSingleton<WorkerInventory>();
			builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkerInventory>());

			var app = builder.Build();

			using (var scope = app.Services.CreateScope()) {
				var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
				await db.Database.MigrateAsync();
				await IdentitySeeder.SeedAsync(scope.ServiceProvider, app.Configuration, app.Logger);
			}

			// Configure the HTTP request pipeline.
			app.UseForwardedHeaders();

			if (!app.Environment.IsDevelopment()) {
				app.UseExceptionHandler("/Error");
				// The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
				app.UseHsts();
			}

			app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
			app.UseHttpsRedirection();

			app.UseAuthentication();
			app.UseAuthorization();

			app.UseAntiforgery();

			// Statische Assets müssen für alle erreichbar bleiben, sonst kann nicht einmal die Login-Seite ihr eigenes CSS/JS laden.
			app.MapStaticAssets().AllowAnonymous();
			app.MapPwa();
			app.MapRazorComponents<App>()
				.AddInteractiveServerRenderMode();

			app.MapPost("/logout", async (SignInManager<ApplicationUser> signInManager, string returnUrl = "/login") => {
				await signInManager.SignOutAsync();
				return Results.LocalRedirect(returnUrl);
			});

			app.MapOrchestrationApi();
			XKWorkstation.Services.Standby.StandbyEndpoints.MapStandbyApi(app);
			XKWorkstation.Services.Gallery.GalleryEndpoints.MapGallery(app);

			await app.RunAsync();
		}
	}
}
