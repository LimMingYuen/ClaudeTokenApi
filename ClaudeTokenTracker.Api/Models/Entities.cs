using System.ComponentModel.DataAnnotations;

namespace ClaudeTokenTracker.Api.Models;

/// <summary>Usage of one assistant API response, copied out of a Claude Code transcript.</summary>
public class UsageMessage
{
    /// <summary>message.id + ":" + requestId. One API response is written as several
    /// transcript lines that repeat the same usage, so this key deduplicates them.</summary>
    [Key, MaxLength(200)]
    public string MessageKey { get; set; } = "";

    [MaxLength(100)] public string SessionId { get; set; } = "";
    [MaxLength(400)] public string Project { get; set; } = "";
    [MaxLength(1000)] public string? Cwd { get; set; }
    public DateTime Timestamp { get; set; }
    [MaxLength(100)] public string? Model { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheCreationTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public bool IsSidechain { get; set; }

    /// <summary>Watch folder the row came from (null for rows imported from the old SQLite file).</summary>
    [MaxLength(800)] public string? SourceFolder { get; set; }

    public DateTime IngestedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>How far each transcript file has been read.</summary>
public class TrackedFile
{
    /// <summary>SHA-256 of the lower-cased full path (SQL Server limits key size, paths can be long).</summary>
    [Key, MaxLength(64)]
    public string PathHash { get; set; } = "";
    public string Path { get; set; } = "";
    public long Offset { get; set; }
    public DateTime LastSeenUtc { get; set; }
}

/// <summary>A folder the watcher monitors (recursively, *.jsonl).</summary>
public class WatchFolder
{
    public int Id { get; set; }
    [MaxLength(800)] public string Path { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastScanUtc { get; set; }
}
