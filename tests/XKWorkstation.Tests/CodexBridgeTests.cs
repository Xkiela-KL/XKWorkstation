using System.Text.Json;
using XKWorkstation.Services.Codex;

namespace XKWorkstation.Tests;

public sealed class CodexBridgeTests : IDisposable {
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xk-codex-test-" + Guid.NewGuid().ToString("N"));
    private sealed class Fake : ICodexBackend {
        public int Calls;
        public bool Crash;
        public async Task<CodexResult> ExecuteAsync(CodexCall call, CancellationToken ct) {
            Interlocked.Increment(ref Calls);
            await Task.Delay(10, ct);
            if (Crash) throw new IOException("Simulated crash after acceptance");
            return new(true, "Simulated only", new { jobId = "test-job" });
        }
    }
    private static CodexCall Power(Guid id, string action = "lock") => new("workstation_power", JsonSerializer.SerializeToElement(new { action, requestId = id.ToString() }));

    [Fact]
    public async Task RunReadsHaveNoMutationReceiptAndRejectUnknownFields() {
        var fake = new Fake(); var dispatcher = new CodexDispatcher(fake, _dir);
        var read = new CodexCall("project_run_read", JsonSerializer.SerializeToElement(new { projectId = "police-game", runId = "run_job_probe" }));
        await dispatcher.InvokeAsync(read, default); await dispatcher.InvokeAsync(read, default);
        Assert.Equal(2, fake.Calls); Assert.False(Directory.Exists(_dir));
        Assert.Throws<ArgumentException>(() => CodexTools.Validate(new("project_run_read", JsonSerializer.SerializeToElement(new { projectId = "police-game", runId = "run_job_probe", requestId = Guid.NewGuid() }))));
        Assert.Throws<ArgumentException>(() => CodexTools.Validate(new("project_runs", JsonSerializer.SerializeToElement(new { projectId = "police-game", shell = "arbitrary" }))));
    }

    [Fact]
    public async Task ConcurrentDuplicatesAndRestartExecuteOnce() {
        var fake = new Fake();
        var dispatcher = new CodexDispatcher(fake, _dir);
        var call = Power(Guid.NewGuid());
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => dispatcher.InvokeAsync(call, default)));
        Assert.All(results, r => Assert.True(r.Ok));
        Assert.Equal(1, fake.Calls);
        Assert.True((await new CodexDispatcher(fake, _dir).InvokeAsync(call, default)).Ok);
        Assert.Equal(1, fake.Calls);
    }
    [Fact]
    public async Task ReusedIdWithDifferentActionCannotExecute() {
        var fake = new Fake();
        var d = new CodexDispatcher(fake, _dir);
        var id = Guid.NewGuid();
        await d.InvokeAsync(Power(id), default);
        Assert.False((await d.InvokeAsync(Power(id, "shutdown"), default)).Ok);
        Assert.Equal(1, fake.Calls);
    }
    [Fact]
    public async Task CrashReceiptBlocksReplayAcrossRestart() {
        var fake = new Fake { Crash = true };
        var call = Power(Guid.NewGuid());
        await Assert.ThrowsAsync<IOException>(() => new CodexDispatcher(fake, _dir).InvokeAsync(call, default));
        fake.Crash = false;
        var result = await new CodexDispatcher(fake, _dir).InvokeAsync(call, default);
        Assert.False(result.Ok);
        Assert.Contains("unbekannt", result.Message);
        Assert.Equal(1, fake.Calls);
    }
    [Theory]
    [InlineData("{\"action\":\"lock\",\"force\":true,\"requestId\":\"00000000-0000-0000-0000-000000000001\"}")]
    [InlineData("{\"action\":\"shell\",\"requestId\":\"00000000-0000-0000-0000-000000000001\"}")]
    [InlineData("{\"action\":\"shutdown\"}")]
    [InlineData("{\"action\":\"lock\",\"requestId\":\"../../escape\"}")]
    [InlineData("{\"action\":\"lock\",\"actor\":\"admin\",\"requestId\":\"00000000-0000-0000-0000-000000000001\"}")]
    public void UnsafeArgumentsRejected(string json) => Assert.Throws<ArgumentException>(() => CodexTools.Validate(new("workstation_power", JsonDocument.Parse(json).RootElement)));
    [Fact]
    public void BrowserCookieCannotAuthenticateMachineBridge() {
        Assert.False(CodexBridgeService.Authorized(null, "test-machine-credential"));
        Assert.False(CodexBridgeService.Authorized("XKWorkstation.Auth=cookie", "test-machine-credential"));
        Assert.False(CodexBridgeService.Authorized("Bearer wrong", "test-machine-credential"));
        Assert.True(CodexBridgeService.Authorized("Bearer test-machine-credential", "test-machine-credential"));
        Assert.False(CodexBridgeService.Authorized("Bearer ", ""));
    }
    [Fact]
    public void MovingBranchCannotBeUsedAsBuildSnapshot() => Assert.Throws<ArgumentException>(() => CodexTools.Validate(new("project_build", JsonSerializer.SerializeToElement(new { projectId = "test", target = "Editor", commit = "main", requestId = Guid.NewGuid().ToString() }))));

    [Fact]
    public async Task ThreadReadsNeverCreateMutationReceiptsAndValidatePaging() {
        var fake = new Fake(); var d = new CodexDispatcher(fake, _dir);
        var read = new CodexCall("project_thread_read", JsonSerializer.SerializeToElement(new { projectId = "police-game", threadId = "codex:test", offset = 0, limit = 25 }));
        await d.InvokeAsync(read, default); await d.InvokeAsync(read, default);
        Assert.Equal(2, fake.Calls); Assert.False(Directory.Exists(_dir));
        Assert.Throws<ArgumentException>(() => CodexTools.Validate(new("project_threads", JsonSerializer.SerializeToElement(new { projectId = "police-game", offset = "shell", limit = 25 }))));
        Assert.Throws<ArgumentException>(() => CodexTools.Validate(new("project_threads", JsonSerializer.SerializeToElement(new { projectId = "police-game", offset = -1, limit = 25 }))));
    }
    [Fact]
    public async Task PlanAndStartReceiptsDeduplicateAcrossRestartAndCannotChangeToolOrPlan() {
        var fake = new Fake(); var d = new CodexDispatcher(fake, _dir); var id = Guid.NewGuid().ToString();
        var plan = new CodexCall("project_plan_submit", JsonSerializer.SerializeToElement(new { projectId = "police-game", provider = "claude-code", worktreeId = "main", plan = "Explicit\nuser plan", requestId = id }));
        Assert.True((await d.InvokeAsync(plan, default)).Ok);
        Assert.True((await new CodexDispatcher(fake, _dir).InvokeAsync(plan, default)).Ok);
        Assert.False((await d.InvokeAsync(new("editor_start", JsonSerializer.SerializeToElement(new { projectId = "police-game", reason = "Start", requestId = id })), default)).Ok);
        Assert.False((await d.InvokeAsync(new("project_plan_submit", JsonSerializer.SerializeToElement(new { projectId = "police-game", provider = "claude-code", worktreeId = "main", plan = "Different plan", requestId = id })), default)).Ok);
        Assert.Equal(1, fake.Calls);
    }
    [Fact]
    public void OutputBoundaryRedactsNestedApprovalsLogsAndCredentialValues() {
        var result = new CodexResult(true, "Read", new { approvals = new[] { "password=local-password", "Bearer private-bearer", "opaque-machine-credential" },
            token = "unknown-format", log = "https://user:private-password@example.test/ sk-ant-secretvalueabcdefghijklmnop" });
        var json = BridgeOutput.Redact(result, "opaque-machine-credential").GetRawText();
        foreach (var hidden in new[] { "local-password", "private-bearer", "opaque-machine-credential", "unknown-format", "private-password", "sk-ant-secretvalueabcdefghijklmnop" }) Assert.DoesNotContain(hidden, json);
        Assert.Contains("REDACTED", json);
    }
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
}
