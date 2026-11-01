using System.Net;
using System.Text;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Tests;
public class RunClientTests {
    private sealed class Env : IHostEnvironment {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
    private sealed class Handler(HttpStatusCode status, string content) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") });
        }
    }
    private static OrchestratorClient Client(HttpStatusCode status, string content) => new(new HttpClient(new Handler(status, content)),
        new OrchestratorOptions { Token = "test-machine-credential" }, new Env(), NullLogger<OrchestratorClient>.Instance);
    [Fact]
    public async Task SizeRejectionSurvivesTransportAndRunReadsUseSameAuthenticatedClient() {
        var client = Client(HttpStatusCode.NotFound, "{\"code\":\"file-size-limit\",\"sizeBytes\":54156514,\"limitBytes\":33554432}");
        var failure = await client.GetThreadsAsync("police-game", "claude-code:vehicle", 0, 1, default);
        Assert.Equal("file-size-limit", failure!.Value.GetProperty("code").GetString());
        var run = await Client(HttpStatusCode.OK, "{\"runId\":\"run_job_probe\",\"state\":\"Completed\",\"answer\":\"confirmed\"}").GetRunsAsync("police-game", "run_job_probe", default);
        Assert.Equal("confirmed", run!.Value.GetProperty("answer").GetString());
        var missing = await Client(HttpStatusCode.NotFound, "{\"error\":\"Run not found\"}").GetRunsAsync("police-game", "foreign", default);
        Assert.Equal("not-found-or-project-mismatch", missing!.Value.GetProperty("code").GetString());
    }
}
