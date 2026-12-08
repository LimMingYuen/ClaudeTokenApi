using System.Globalization;
using System.Text.Json;
using ClaudeTokenTracker.Api.Models;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>The parser that turns one transcript line into a <see cref="UsageMessage"/>.</summary>
public static class TranscriptParser
{
    /// <summary>Returns the usage of one assistant transcript line.</summary>
    public static UsageMessage? Parse(ReadOnlySpan<byte> line, string filePath)
    {
        if (line.IsEmpty) return null;
        try
        {
            using var doc = JsonDocument.Parse(line.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "type") != "assistant") return null;
            if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object) return null;
            if (!msg.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object) return null;
            var id = Str(msg, "id");
            if (string.IsNullOrEmpty(id)) return null;

            var file = new FileInfo(filePath);
            var cacheWrite = Num(u, "cache_creation_input_tokens");
            return new UsageMessage
            {
                MessageKey = Truncate(id + ":" + (Str(root, "requestId") ?? ""), 200)!,
                SessionId = Truncate(Str(root, "sessionId") ?? Path.GetFileNameWithoutExtension(filePath), 100)!,
                Project = Truncate(ProjectName(file), 400)!,
                Cwd = Truncate(Str(root, "cwd"), 1000),
                Timestamp = ParseTime(Str(root, "timestamp")) ?? file.LastWriteTimeUtc,
                Model = Truncate(Str(msg, "model"), 100),
                InputTokens = Num(u, "input_tokens"),
                OutputTokens = Num(u, "output_tokens"),
                CacheCreationTokens = cacheWrite,
                CacheWrite1hTokens = u.TryGetProperty("cache_creation", out var cc) && cc.ValueKind == JsonValueKind.Object
                    ? Num(cc, "ephemeral_1h_input_tokens") : cacheWrite,
                CacheReadTokens = Num(u, "cache_read_input_tokens"),
                WebSearchRequests = u.TryGetProperty("server_tool_use", out var st) && st.ValueKind == JsonValueKind.Object
                    ? Num(st, "web_search_requests") : 0,
                IsFast = Str(u, "speed") == "fast",
                IsSidechain = root.TryGetProperty("isSidechain", out var sc) && sc.ValueKind == JsonValueKind.True,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Returns the name of the folder directly under the <c>projects</c> folder.</summary>
    private static string ProjectName(FileInfo file)
    {
        var dir = file.Directory;
        while (dir?.Parent is { } parent)
        {
            if (parent.Name.Equals("projects", StringComparison.OrdinalIgnoreCase)) return dir.Name;
            dir = parent;
        }
        return file.Directory?.Name ?? "";
    }

    /// <summary>Returns a string property of a JSON object.</summary>
    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Returns an integer property of a JSON object.</summary>
    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    /// <summary>Returns a timestamp parsed as UTC.</summary>
    private static DateTime? ParseTime(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>Returns a string cut to a maximum length.</summary>
    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
