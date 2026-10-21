using XKWorkstation.Models.Orchestration;

namespace XKWorkstation.Services.Orchestration {
	public static class OrchestrationSetup {
		public static IServiceCollection AddOrchestration(this IServiceCollection services, IConfiguration configuration) {
			var options = configuration.GetSection("Orchestrator").Get<OrchestratorOptions>() ?? new OrchestratorOptions();
			services.AddSingleton(options);
			services.AddHttpClient(nameof(OrchestratorClient));
			// Singleton, weil Projektion, Power-Gate und Claude-Start (alle Singletons) ihn nutzen.
			services.AddSingleton(sp => new OrchestratorClient(
				sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(OrchestratorClient)), options,
				sp.GetRequiredService<IHostEnvironment>(), sp.GetRequiredService<ILogger<OrchestratorClient>>()));
			services.AddSingleton<OrchestratorProjection>();
			services.AddHostedService(sp => sp.GetRequiredService<OrchestratorProjection>());
			services.AddSingleton<PowerGate>();
			services.AddSingleton<IdleWatchService>();
			services.AddHostedService(sp => sp.GetRequiredService<IdleWatchService>());
			services.AddScoped<ProjectCommandService>();
			return services;
		}

		/// <summary>
		/// Lesende JSON-Endpunkte für die Projektansicht (Cookie-Anmeldung, nur GET). Befehle laufen bewusst
		/// ausschließlich über die interaktive Oberfläche, damit keine CSRF-anfällige Cookie-API für Mutationen entsteht.
		/// </summary>
		public static void MapOrchestrationApi(this WebApplication app) {
			var api = app.MapGroup("/api/v1/projects").RequireAuthorization();
			api.MapGet("/", (OrchestratorProjection p) => Results.Json(new {
				connection = p.Connection.ToString(),
				lastUpdateUtc = p.LastSuccess,
				projects = p.Latest?.Projects.Select(x => new { x.Id, x.Name, x.Kind, x.Branch, x.Head, agents = x.Agents.Count, activeJobs = x.Jobs.Count(j => j.IsActive) })
			}, OrchestratorClient.JsonOptions));
			api.MapGet("/{id}/overview", (string id, OrchestratorProjection p) => p.Project(id) is { } x
				? Results.Json(new {
					connection = p.Connection.ToString(), lastUpdateUtc = p.LastSuccess, sequence = p.Latest!.Sequence,
					x.Id, x.Name, x.Branch, x.Head, x.Editor, x.FileLocks, x.Leases, x.Reservations, x.Approvals,
					jobs = x.Jobs.Where(j => j.IsActive), worktrees = x.Worktrees.Count
				}, OrchestratorClient.JsonOptions)
				: Results.NotFound());
			api.MapGet("/{id}/agents", (string id, OrchestratorProjection p) => p.Project(id) is { } x
				? Results.Json(new { connection = p.Connection.ToString(), lastUpdateUtc = p.LastSuccess, x.Agents }, OrchestratorClient.JsonOptions)
				: Results.NotFound());
			api.MapGet("/{id}/jobs", (string id, OrchestratorProjection p) => p.Project(id) is { } x
				? Results.Json(new { connection = p.Connection.ToString(), x.Jobs }, OrchestratorClient.JsonOptions)
				: Results.NotFound());
		}
	}
}
