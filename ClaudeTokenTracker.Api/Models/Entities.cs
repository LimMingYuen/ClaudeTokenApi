using System.ComponentModel.DataAnnotations;

namespace ClaudeTokenTracker.Api.Models;

/// <summary>One row per assistant API response read from a Claude Code transcript.</summary>
public class UsageMessage
{
    public long Id { get; set; }

    /// <summary>Deduplication key, as <c>message.id:requestId</c>.</summary>
    [MaxLength(200)]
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

    /// <summary>Watch folder the row came from, as a normalized full path.</summary>
    [MaxLength(800)] public string? SourceFolder { get; set; }

    public DateTime IngestedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>One row per UTC hour, session, project, model and watch folder of usage rolled up from <see cref="UsageMessage"/>.</summary>
public class UsageHour
{
    public long Id { get; set; }

    /// <summary>Start of the hour, in UTC.</summary>
    public DateTime HourUtc { get; set; }

    [MaxLength(100)] public string SessionId { get; set; } = "";
    [MaxLength(400)] public string Project { get; set; } = "";
    [MaxLength(100)] public string? Model { get; set; }

    /// <summary>Watch folder the rows came from, as a normalized full path.</summary>
    [MaxLength(800)] public string? SourceFolder { get; set; }

    /// <summary>Number of usage rows summed into this one.</summary>
    public long Messages { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheCreationTokens { get; set; }
    public long CacheReadTokens { get; set; }

    /// <summary>Earliest message time in the hour, in UTC.</summary>
    public DateTime FirstUtc { get; set; }

    /// <summary>Latest message time in the hour, in UTC.</summary>
    public DateTime LastUtc { get; set; }
}

/// <summary>One row per transcript file the ingestor has read.</summary>
public class TrackedFile
{
    public long Id { get; set; }

    /// <summary>Lookup key, as the SHA-256 hex of the lower-cased full path.</summary>
    [MaxLength(64)]
    public string PathHash { get; set; } = "";
    public string Path { get; set; } = "";

    /// <summary>Read position, in bytes from the start of the file.</summary>
    public long Offset { get; set; }

    public DateTime LastSeenUtc { get; set; }
}

/// <summary>One row per folder the watcher monitors for <c>*.jsonl</c> files, subfolders included.</summary>
public class WatchFolder
{
    public int Id { get; set; }
    [MaxLength(800)] public string Path { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastScanUtc { get; set; }
}
