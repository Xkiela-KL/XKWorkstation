using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Services.Codex;

/// <summary>Persist before executing. Crash/timeout receipts are never retried as a new side effect.</summary>
public sealed class CodexDispatcher(ICodexBackend backend, string receiptDirectory) {
    private readonly SemaphoreSlim _writes = new(1, 1);
    private sealed record Receipt(string Digest, CodexResult Result);
    public async Task<CodexResult> InvokeAsync(CodexCall call, CancellationToken ct) {
        CodexTools.Validate(call);
        if (!CodexTools.Writes.Contains(call.Tool)) return await backend.ExecuteAsync(call, ct);
        await _writes.WaitAsync(ct);
        try {
            Directory.CreateDirectory(receiptDirectory);
            var key = Guid.Parse(call.Arguments.GetProperty("requestId").GetString()!).ToString("N");
            var canonical = JsonSerializer.Serialize(call.Arguments.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).ToDictionary(p => p.Name, p => p.Value));
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(call.Tool + "\n" + canonical)));
            var path = Path.Combine(receiptDirectory, key + ".json");
            if (File.Exists(path)) {
                var existing = JsonSerializer.Deserialize<Receipt>(await File.ReadAllTextAsync(path, ct), OrchestratorClient.JsonOptions) ?? throw new IOException("Invalid receipt.");
                return existing.Digest == digest ? existing.Result : new(false, "requestId wurde bereits mit anderen Parametern verwendet.");
            }
            var unknown = new CodexResult(false, "Ausgang unbekannt oder Ausführung noch nicht abgeschlossen. Nicht mit neuer requestId wiederholen; Status prüfen.");
            Save(path, new(digest, unknown));
            var result = await backend.ExecuteAsync(call, ct);
            Save(path, new(digest, result));
            return result;
        } finally { _writes.Release(); }
    }
    private static void Save(string path, Receipt receipt) {
        var tmp = path + ".tmp";
        using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) {
            JsonSerializer.Serialize(file, receipt, OrchestratorClient.JsonOptions);
            file.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}
