using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using XKWorkstation.Services.Orchestration;

namespace XKWorkstation.Services.Codex;

/// <summary>Defense in depth at the private MCP output boundary, including existing snapshots and job approvals.</summary>
public static class BridgeOutput {
    public static JsonElement Redact(CodexResult result, string credential) {
        string Clean(string text) {
            if (!string.IsNullOrEmpty(credential)) text = text.Replace(credential, "[REDACTED]", StringComparison.Ordinal);
            text = Regex.Replace(text, @"-----BEGIN [^-]*PRIVATE KEY-----[\s\S]*?(-----END [^-]*PRIVATE KEY-----|\z)", "[REDACTED PRIVATE KEY]", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
            text = Regex.Replace(text, @"(?i)\b(?:sk-(?:ant-)?[a-z0-9_-]{12,}|gh[pousr]_[a-z0-9_]{16,}|github_pat_[a-z0-9_]{16,})\b", "[REDACTED]", RegexOptions.NonBacktracking);
            text = Regex.Replace(text, @"(?i)(\b(?:bearer|basic)\s+)[a-z0-9+/_.=:-]+", "$1[REDACTED]", RegexOptions.NonBacktracking);
            text = Regex.Replace(text, "(?i)([\\\"']?(?:[a-z0-9_-]*(?:token|password|passwd|secret|api[_-]?key|credential|authorization|cookie)[a-z0-9_-]*)[\\\"']?\\s*[:=]\\s*)(?:\\\"[^\\\"]*\\\"|'[^']*'|[^\\s,;}]+)", "$1[REDACTED]", RegexOptions.NonBacktracking);
            return Regex.Replace(text, @"(?i)(https?://)[^\s/@:]+:[^\s/@]+@", "$1[REDACTED]@", RegexOptions.NonBacktracking);
        }
        var node = JsonSerializer.SerializeToNode(result, OrchestratorClient.JsonOptions)!;
        void Walk(JsonNode n) {
            if (n is JsonObject obj) foreach (var key in obj.Select(x => x.Key).ToList()) {
                if (obj[key] is JsonValue v && v.TryGetValue<string>(out var s)) obj[key] =
                    Regex.IsMatch(key, "(?i)(token|password|secret|credential|authorization|cookie|api.?key)") ? "[REDACTED]" : Clean(s);
                else if (obj[key] is { } child) Walk(child);
            }
            else if (n is JsonArray array) for (var i = 0; i < array.Count; i++) {
                if (array[i] is JsonValue v && v.TryGetValue<string>(out var s)) array[i] = Clean(s);
                else if (array[i] is { } child) Walk(child);
            }
        }
        Walk(node); return JsonSerializer.SerializeToElement(node);
    }
}
