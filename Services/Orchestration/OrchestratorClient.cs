using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using XKWorkstation.Models.Orchestration;

namespace XKWorkstation.Services.Orchestration {
	public sealed class OrchestratorOptions {
		/// <summary>Aus, solange kein Token hinterlegt ist; dann verhält sich die App wie vorher.</summary>
		public bool Enabled { get; set; } = true;

		/// <summary>Lokaler Endpunkt des Reverse-Tunnels vom Windows-Dienst (nur Loopback).</summary>
		public string BaseUrl { get; set; } = "http://127.0.0.1:5090";

		/// <summary>Datei mit dem Maschinen-Token (Rechte 600). Alternativ Orchestrator__Token als Umgebungsvariable.</summary>
		public string TokenFile { get; set; } = "data/orchestrator.token";

		public string? Token { get; set; }

		/// <summary>Automatische Energieaktionen (Timer, Tagesplan) ausführen, wenn der Dienst nicht erreichbar ist.</summary>
		public bool AutomaticPowerWhenUnreachable { get; set; }

		public int PollSeconds { get; set; } = 3;
	}

	/// <summary>HTTP-Client für die Maschinen-API des Windows-Orchestrators. Wirft nie; Fehler werden zu Ergebnissen.</summary>
	public sealed class OrchestratorClient {
		public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
		};

		private readonly HttpClient _http;
		private readonly ILogger<OrchestratorClient> _log;

		public bool Configured { get; }

		public OrchestratorClient(HttpClient http, OrchestratorOptions options, IHostEnvironment env, ILogger<OrchestratorClient> log) {
			_http = http;
			_log = log;
			var token = options.Token;
			if (string.IsNullOrWhiteSpace(token)) {
				var path = Path.IsPathRooted(options.TokenFile) ? options.TokenFile : Path.Combine(env.ContentRootPath, options.TokenFile);
				if (File.Exists(path))
					token = File.ReadAllText(path).Trim();
			}
			Configured = options.Enabled && !string.IsNullOrWhiteSpace(token);
			_http.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
			// The cold transcript scan may decompress older histories; ordinary API calls retain their 15 s deadline below.
			_http.Timeout = TimeSpan.FromSeconds(50);
			if (Configured)
				_http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
		}

		public Task<HostSnapshot?> GetSnapshotAsync(CancellationToken ct) => GetAsync<HostSnapshot>("api/v1/snapshot", ct);

		public Task<JsonElement?> GetThreadsAsync(string projectId, string? threadId, int offset, int limit, CancellationToken ct) =>
			GetThreadJsonAsync($"api/v1/projects/{Uri.EscapeDataString(projectId)}/threads" +
				(threadId is null ? "" : "/" + Uri.EscapeDataString(threadId)) + $"?offset={offset}&limit={limit}", ct);

		private async Task<JsonElement?> GetThreadJsonAsync(string path, CancellationToken ct) {
			if (!Configured) return null;
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
			timeout.CancelAfter(TimeSpan.FromSeconds(45));
			try {
                using var response = await _http.GetAsync(path, timeout.Token);
                if (response.IsSuccessStatusCode || (int)response.StatusCode is 404 or 422)
                    {
                    var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions, timeout.Token);
                    return response.IsSuccessStatusCode || body.TryGetProperty("code", out _) ? body :
                        JsonSerializer.SerializeToElement(new { code = "not-found-or-project-mismatch" });
                }
                return JsonSerializer.SerializeToElement(new { code = "thread-http-" + (int)response.StatusCode });
            }
			catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return null; }
		}

        public Task<JsonElement?> GetRunsAsync(string projectId, string? runId, CancellationToken ct) =>
            GetThreadJsonAsync($"api/v1/projects/{Uri.EscapeDataString(projectId)}/runs" +
                (runId is null ? "" : "/" + Uri.EscapeDataString(runId)), ct);

		public Task<List<EventDto>?> GetActivityAsync(string projectId, int limit, CancellationToken ct) =>
			GetAsync<List<EventDto>>($"api/v1/projects/{Uri.EscapeDataString(projectId)}/activity?limit={limit}", ct);

		public Task<JobDetailDto?> GetJobAsync(string jobId, CancellationToken ct) =>
			GetAsync<JobDetailDto>($"api/v1/jobs/{Uri.EscapeDataString(jobId)}", ct);

		public Task<OrchestratorReply> SubmitJobAsync(string projectId, string type, object parameters, string idempotencyKey, ActorDto actor) =>
			PostAsync($"api/v1/projects/{Uri.EscapeDataString(projectId)}/jobs", new { type, @params = parameters, idempotencyKey, actor });

		public Task<OrchestratorReply> CancelJobAsync(string jobId, ActorDto actor) =>
			PostAsync($"api/v1/jobs/{Uri.EscapeDataString(jobId)}/cancel", new { actor });

		public Task<OrchestratorReply> ReconcileJobAsync(string jobId, string outcome, ActorDto actor) =>
			PostAsync($"api/v1/jobs/{Uri.EscapeDataString(jobId)}/reconcile", new { outcome, actor });

		public Task<OrchestratorReply> DecideApprovalAsync(string approvalId, bool approve, ActorDto actor) =>
			PostAsync($"api/v1/approvals/{Uri.EscapeDataString(approvalId)}/decision", new { approve, actor });

		public Task<OrchestratorReply> RegisterAgentAsync(string projectId, string name, string? worktreeId, string provider, ActorDto actor) =>
			PostAsync($"api/v1/projects/{Uri.EscapeDataString(projectId)}/agents", new { name, worktreeId, provider, actor });

		public Task<OrchestratorReply> SetRemoteApprovalsAsync(bool enabled, ActorDto actor) =>
			PostAsync("api/v1/permissions/settings", new { enabled, actor });

		public Task<OrchestratorReply> DecidePermissionAsync(string id, bool allow, ActorDto actor) =>
			PostAsync($"api/v1/permissions/{Uri.EscapeDataString(id)}/decision", new { allow, actor });

		public Task<OrchestratorReply> AcknowledgeAgentAsync(string agentId, ActorDto actor) =>
			PostAsync($"api/v1/agents/{Uri.EscapeDataString(agentId)}/acknowledge", new { actor });

		public Task<OrchestratorReply> RemoveAgentAsync(string agentId, ActorDto actor) =>
			PostAsync($"api/v1/agents/{Uri.EscapeDataString(agentId)}/remove", new { actor });

		public Task<OrchestratorReply> ResolveReservationAsync(string id, string resolution, ActorDto actor) =>
			PostAsync($"api/v1/reservations/{Uri.EscapeDataString(id)}/resolve", new { resolution, actor });

		public Task<OrchestratorReply> ReconcileLeaseAsync(string groupId, ActorDto actor) =>
			PostAsync($"api/v1/leases/{Uri.EscapeDataString(groupId)}/reconcile", new { actor });

		public async Task<MaintenanceCheckDto?> CheckMaintenanceAsync(string action, bool reserve, ActorDto actor, CancellationToken ct) {
			if (!Configured)
				return null;
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
			timeout.CancelAfter(TimeSpan.FromSeconds(15));
			ct = timeout.Token;
			try {
				using var res = await _http.PostAsJsonAsync("api/v1/host/maintenance-check", new { action, reserve, actor }, JsonOptions, ct);
				return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<MaintenanceCheckDto>(JsonOptions, ct) : null;
			} catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) {
				_log.LogInformation("Wartungsprüfung nicht möglich: {Error}", ex.Message);
				return null;
			}
		}

		public Task<OrchestratorReply> ReleaseMaintenanceAsync(string groupId, ActorDto actor) =>
			PostAsync("api/v1/host/maintenance-release", new { groupId, actor });

		private async Task<T?> GetAsync<T>(string path, CancellationToken ct) where T : class {
			if (!Configured)
				return null;
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
			timeout.CancelAfter(TimeSpan.FromSeconds(15));
			ct = timeout.Token;
			try {
				return await _http.GetFromJsonAsync<T>(path, JsonOptions, ct);
			} catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) {
				_log.LogDebug("Orchestrator-Abfrage {Path} fehlgeschlagen: {Error}", path, ex.Message);
				return null;
			}
		}

		private async Task<OrchestratorReply> PostAsync(string path, object body) {
			if (!Configured)
				return new OrchestratorReply(false, 0, "Orchestrator ist nicht eingerichtet.");
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
			try {
				using var res = await _http.PostAsJsonAsync(path, body, JsonOptions, timeout.Token);
				var text = await res.Content.ReadAsStringAsync(timeout.Token);
				string? message = null, jobId = null;
				try {
					using var doc = JsonDocument.Parse(text);
					if (doc.RootElement.ValueKind == JsonValueKind.Object) {
						if (doc.RootElement.TryGetProperty("error", out var e))
							message = e.GetString();
						if (doc.RootElement.TryGetProperty("jobId", out var j))
							jobId = j.GetString();
					}
				} catch (JsonException) {
					// keine JSON-Antwort
				}
				return new OrchestratorReply(res.IsSuccessStatusCode, (int)res.StatusCode, message ?? (res.IsSuccessStatusCode ? "Angenommen" : $"HTTP {(int)res.StatusCode}"), jobId);
			} catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) {
				return new OrchestratorReply(false, 503, "Orchestrator nicht erreichbar – Befehl wurde nicht übermittelt.");
			}
		}
	}
}
