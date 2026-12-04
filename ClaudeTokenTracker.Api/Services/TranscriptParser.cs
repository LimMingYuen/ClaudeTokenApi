using System.Globalization;
using System.Text.Json;
using ClaudeTokenTracker.Api.Models;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>Turns one line of a Claude Code transcript (.jsonl) into a UsageMessage.</summary>
public static class TranscriptParser
{
    /// <returns>A message for assistant lines that carry usage; null for everything else.</returns>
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
                CacheCreationTokens = Num(u, "cache_creation_input_tokens"),
                CacheReadTokens = Num(u, "cache_read_input_tokens"),
                IsSidechain = root.TryGetProperty("isSidechain", out var sc) && sc.ValueKind == JsonValueKind.True,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Project folder name: the folder directly under ".../projects".
    /// Subagent files live in projects/&lt;project&gt;/&lt;session&gt;/subagents/.</summary>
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

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    private static DateTime? ParseTime(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
