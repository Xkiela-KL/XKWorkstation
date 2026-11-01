using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Services.Codex;

/// <summary>A private Unix socket, not an endpoint on the public dashboard listener.</summary>
public sealed class CodexBridgeService(IConfiguration config, IHostEnvironment environment,
    OrchestratorOptions orchestrator, ICodexBackend backend, ILogger<CodexBridgeService> log) : BackgroundService {
    public static bool Authorized(string? header, string token) {
        if (string.IsNullOrWhiteSpace(token) || header is null || !header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(header[7..])), SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        if (!config.GetValue<bool>("CodexBridge:Enabled")) return;
        if (!OperatingSystem.IsLinux()) { log.LogWarning("Codex bridge requires Linux; disabled."); return; }
        try {
            // Reuse the existing machine credential; never expose it to Codex arguments or tool output.
            var tokenPath = Path.IsPathRooted(orchestrator.TokenFile) ? orchestrator.TokenFile : Path.Combine(environment.ContentRootPath, orchestrator.TokenFile);
            if (!orchestrator.Enabled || !File.Exists(tokenPath)) throw new InvalidOperationException("Machine credential missing.");
            var mode = File.GetUnixFileMode(tokenPath);
            if ((mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
                throw new InvalidOperationException("Machine credential permissions must be private.");
            var token = (await File.ReadAllTextAsync(tokenPath, stoppingToken)).Trim();
            if (token.Length < 16) throw new InvalidOperationException("Machine credential invalid.");
            var directory = Path.Combine(environment.ContentRootPath, "data", "codex-bridge");
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var socket = Path.Combine(directory, "bridge.sock");
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = environment.ContentRootPath });
            builder.Configuration.Sources.Clear();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => {
                k.AddServerHeader = false;
                k.Limits.MaxRequestBodySize = 100000;
                k.ListenUnixSocket(socket, o => o.Protocols = HttpProtocols.Http1);
            });
            await using var app = builder.Build();
            var dispatcher = new CodexDispatcher(backend, Path.Combine(directory, "receipts"));
            app.Use(async (context, next) => {
                if (!Authorized(context.Request.Headers.Authorization, token)) {
                    context.Response.StatusCode = 401;
                    return;
                }
                try { await next(context); }
                catch (ArgumentException) { context.Response.StatusCode = 400; await context.Response.WriteAsJsonAsync(new CodexResult(false, "Ungültiger Werkzeugaufruf.")); }
                catch (JsonException) { context.Response.StatusCode = 400; await context.Response.WriteAsJsonAsync(new CodexResult(false, "Ungültiges JSON.")); }
                catch (Exception ex) when (ex is not OperationCanceledException) {
                    // No raw exceptions, arguments or credentials in logs/response.
                    log.LogWarning("Codex bridge request failed ({Type}).", ex.GetType().Name);
                    context.Response.StatusCode = 503;
                    await context.Response.WriteAsJsonAsync(new CodexResult(false, "Werkzeug nicht verfügbar; bei Mutationen Ausgang unbekannt. Dieselbe requestId beibehalten."));
                }
            });
            app.MapGet("/tools", () => Results.Json(new { tools = CodexTools.Definitions, instructions = CodexTools.Instructions }));
            app.MapPost("/invoke", async (CodexCall call, HttpContext context) =>
                Results.Json(BridgeOutput.Redact(await dispatcher.InvokeAsync(call, context.RequestAborted), token), OrchestratorClient.JsonOptions));
            await app.StartAsync(stoppingToken);
            File.SetUnixFileMode(socket, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            log.LogInformation("Codex bridge ready on private Unix socket.");
            try { await Task.Delay(Timeout.Infinite, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            await app.StopAsync(CancellationToken.None);
        } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex) { log.LogError("Codex bridge disabled ({Type}); dashboard remains available.", ex.GetType().Name); }
    }
}
