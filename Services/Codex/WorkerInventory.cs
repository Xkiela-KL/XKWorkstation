using System.Diagnostics;
using System.Text.Json;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Services.Codex;

public sealed record WorkerRow(string Id, string Name, string Provider, string Host, string Project, string ProjectPath,
    string? RegisteredProjectId, string State, DateTimeOffset? LastActivity, string Source, bool Stale);
public sealed record WorkerSource(string Name, string Host, string Status, DateTimeOffset? LastSuccess, int Count, bool Truncated);
public sealed class MetadataThread {
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Cwd { get; set; }
    public long? UpdatedAt { get; set; }
}
public sealed class MetadataSnapshot {
    public bool Ok { get; set; }
    public bool Truncated { get; set; }
    public List<MetadataThread> Threads { get; set; } = [];
}

/// <summary>Read-only inventory. Metadata histories never masquerade as live running workers.</summary>
public sealed class WorkerInventory(IConfiguration configuration, IHostEnvironment environment, RemoteCommandService remote,
    OrchestratorProjection projection, ILogger<WorkerInventory> log) : BackgroundService {
    private sealed record SourceState(MetadataSnapshot Snapshot, DateTimeOffset? LastSuccess, bool Available);
    private SourceState _pi = new(new(), null, false);
    private SourceState _windows = new(new(), null, false);
    public event Action? Changed;
    public bool Enabled => configuration.GetValue<bool>("CodexBridge:Enabled");
    private static bool Stale(SourceState source) => !source.Available || source.LastSuccess is null || DateTimeOffset.UtcNow - source.LastSuccess > TimeSpan.FromSeconds(150);
    public IReadOnlyList<WorkerSource> Sources() {
        var pi = _pi; var windows = _windows;
        string Status(SourceState source) => !Enabled ? "Nicht eingerichtet" : Stale(source) ? "Nicht erreichbar / Stand veraltet" : "Metadaten erreichbar · kein Live-Status";
        return [new("Codex-Sitzungen", "Raspberry Pi", Status(pi), pi.LastSuccess, pi.Snapshot.Threads.Count, pi.Snapshot.Truncated),
            new("Codex-Sitzungen", "Windows", Status(windows), windows.LastSuccess, windows.Snapshot.Threads.Count, windows.Snapshot.Truncated),
            new("Orchestrator / Claude-Beobachtung", "Windows", projection.IsConnected ? "Verbunden · beobachtete Agenten" : "Nicht erreichbar / Stand veraltet", projection.LastSuccess, projection.Latest?.Projects.Sum(p => p.Agents.Count) ?? 0, false)];
    }
    public static string WorkspaceName(string? path) => string.IsNullOrWhiteSpace(path) ? "Ohne Projektordner" : path.TrimEnd('/', '\\').Split('/', '\\').LastOrDefault() ?? path;
    public static IReadOnlyList<WorkerRow> MetadataRows(MetadataSnapshot snapshot, string host, bool stale) => snapshot.Threads
        .Where(t => !string.IsNullOrWhiteSpace(t.Id)).Select(t => new WorkerRow($"{host}:codex:{t.Id}", t.Name, "Codex", host,
            WorkspaceName(t.Cwd), t.Cwd ?? "", null, "Verlauf · Live-Status unbekannt", SafeTime(t.UpdatedAt), "Codex thread/list (lesend)", stale)).ToList();
    private static DateTimeOffset? SafeTime(long? value) {
        try { return value is { } v ? DateTimeOffset.FromUnixTimeSeconds(v) : null; } catch (ArgumentOutOfRangeException) { return null; }
    }
    public IReadOnlyList<WorkerRow> Rows() {
        var pi = _pi; var windows = _windows;
        var rows = MetadataRows(pi.Snapshot, "Raspberry Pi", Stale(pi)).Concat(MetadataRows(windows.Snapshot, "Windows", Stale(windows))).ToDictionary(r => r.Id);
        foreach (var project in projection.Latest?.Projects ?? []) {
            foreach (var a in project.Agents) {
                var provider = a.Provider.StartsWith("claude", StringComparison.OrdinalIgnoreCase) ? "Claude" : a.Provider.Equals("codex", StringComparison.OrdinalIgnoreCase) ? "Codex" : a.Provider;
                var id = $"Windows:{(provider == "Codex" ? "codex" : a.Provider)}:{(string.IsNullOrEmpty(a.SessionId) ? a.Id : a.SessionId)}";
                rows[id] = new(id, a.Name, provider, "Windows", project.Name, a.Cwd ?? project.RepoRoot, project.Id, a.State,
                    a.LastEventUtc, "Windows-Orchestrator · " + a.Provider, !projection.IsConnected);
            }
        }
        return rows.Values.OrderByDescending(r => r.LastActivity).ToList();
    }
    protected override async Task ExecuteAsync(CancellationToken ct) {
        if (!Enabled || !OperatingSystem.IsLinux()) return;
        while (!ct.IsCancellationRequested) {
            try { _pi = Update(_pi, await ReadPi(ct)); } catch (Exception ex) when (ex is not OperationCanceledException) { _pi = _pi with { Available = false }; log.LogDebug("Pi metadata unavailable ({Type}).", ex.GetType().Name); }
            try {
                var reply = await remote.RunAsync("powershell -NoProfile -NonInteractive -File C:\\Users\\leonl\\.local\\bin\\xkworkstation-codex-observer.ps1", 25);
                _windows = Update(_windows, reply.Success ? Parse(reply.StdOut) : null);
            } catch (Exception ex) when (ex is not OperationCanceledException) { _windows = _windows with { Available = false }; log.LogDebug("Windows metadata unavailable ({Type}).", ex.GetType().Name); }
            Changed?.Invoke();
            await Task.Delay(TimeSpan.FromSeconds(60), ct);
        }
    }
    private static SourceState Update(SourceState previous, MetadataSnapshot? next) => next?.Ok == true
        ? new(next, DateTimeOffset.UtcNow, true) : previous with { Available = false };
    private static MetadataSnapshot? Parse(string json) => JsonSerializer.Deserialize<MetadataSnapshot>(json, OrchestratorClient.JsonOptions);
    private async Task<MetadataSnapshot?> ReadPi(CancellationToken ct) {
        var info = new ProcessStartInfo("/usr/bin/python3") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(Path.Combine(environment.ContentRootPath, "integrations", "codex", "observe_pi.py"));
        using var process = Process.Start(info) ?? throw new IOException("Metadata process unavailable.");
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var errors = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { if (!process.HasExited) process.Kill(entireProcessTree: true); throw; }
        await errors;
        return process.ExitCode == 0 ? Parse(await output) : null;
    }
}
