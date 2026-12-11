using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Models;
using ClaudeTokenTracker.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Endpoints;

/// <summary>One set of token totals and their list price in USD as sent to the GUI.</summary>
public record Totals(long Messages, long Input, long Output, long CacheWrite, long CacheRead, decimal Cost)
{
    public long Total => Input + Output + CacheWrite + CacheRead;
}

/// <summary>One usage summary as sent to the GUI.</summary>
public record Summary(Totals AllTime, Totals Today, Totals Last7Days, Totals Last30Days, DateTime? FirstSeen, DateTime? LastSeen);

/// <summary>One day of token totals as sent to the GUI.</summary>
public record DailyRow(DateTime Day, Totals Totals);

/// <summary>One day of one model's token totals as sent to the GUI.</summary>
public record DailyModelRow(DateTime Day, string Model, Totals Totals);

/// <summary>One local hour of token totals as sent to the GUI.</summary>
public record HourlyRow(DateTime Day, int Hour, Totals Totals);

/// <summary>One breakdown group as sent to the GUI.</summary>
public record BreakdownRow(string Key, Totals Totals, DateTime First, DateTime Last)
{
    /// <summary>Standard-speed price of the model, set only when grouped by model.</summary>
    public ModelPrice? Price { get; init; }
}

/// <summary>The row shape that the usage queries read from both usage rows and hourly totals.</summary>
public class UsageRow
{
    /// <summary>Message time, or start of the hour for a total, in UTC.</summary>
    public DateTime Timestamp { get; init; }

    /// <summary>Earliest message time, in UTC.</summary>
    public DateTime First { get; init; }

    /// <summary>Latest message time, in UTC.</summary>
    public DateTime Last { get; init; }

    public string SessionId { get; init; } = "";
    public string Project { get; init; } = "";
    public string? Model { get; init; }
    public string? SourceFolder { get; init; }

    /// <summary>Number of usage rows, 1 for a single message.</summary>
    public long Messages { get; init; }
    public long InputTokens { get; init; }
    public long OutputTokens { get; init; }
    public long CacheCreationTokens { get; init; }
    public long CacheReadTokens { get; init; }

    /// <summary>List price, in USD, or null for a model without a price.</summary>
    public decimal? CostUsd { get; init; }
}

/// <summary>One watch folder change as received from the GUI.</summary>
public record FolderRequest(string Path, bool? Enabled);

/// <summary>The endpoint group that maps the usage and watch folder API.</summary>
public static class UsageEndpoints
{
    /// <summary>Builds the <c>/api</c> routes for usage and watch folders.</summary>
    public static void MapUsageApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/usage/summary", async (UsageDbContext db, string? folder) =>
        {
            var q = Filter(db, folder, null);
            var now = DateTime.UtcNow;
            var today = DateTime.Today.ToUniversalTime();
            return new Summary(
                await Sum(q),
                await Sum(q.Where(m => m.Timestamp >= today)),
                await Sum(q.Where(m => m.Timestamp >= now.AddDays(-7))),
                await Sum(q.Where(m => m.Timestamp >= now.AddDays(-30))),
                await q.MinAsync(m => (DateTime?)m.First),
                await q.MaxAsync(m => (DateTime?)m.Last));
        });

        api.MapGet("/usage/daily", async (UsageDbContext db, int? days, string? folder, int? tzOffsetMinutes) =>
        {
            var offset = tzOffsetMinutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
            var rows = await Filter(db, folder, days ?? 30)
                .Select(m => new { Day = m.Timestamp.AddMinutes(offset).Date, m.Messages, m.InputTokens, m.OutputTokens, m.CacheCreationTokens, m.CacheReadTokens, m.CostUsd })
                .GroupBy(m => m.Day)
                .Select(g => new
                {
                    g.Key, N = g.Sum(x => x.Messages), I = g.Sum(x => x.InputTokens), O = g.Sum(x => x.OutputTokens),
                    W = g.Sum(x => x.CacheCreationTokens), R = g.Sum(x => x.CacheReadTokens), C = g.Sum(x => x.CostUsd) ?? 0,
                })
                .OrderBy(g => g.Key).ToListAsync();
            return rows.Select(g => new DailyRow(g.Key, new Totals(g.N, g.I, g.O, g.W, g.R, g.C)));
        });

        api.MapGet("/usage/daily/models", async (UsageDbContext db, int? days, string? folder, int? tzOffsetMinutes) =>
        {
            var offset = tzOffsetMinutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
            var rows = await Filter(db, folder, days ?? 30)
                .Select(m => new { Day = m.Timestamp.AddMinutes(offset).Date, Model = m.Model ?? "(unknown)", m.Messages, m.InputTokens, m.OutputTokens, m.CacheCreationTokens, m.CacheReadTokens, m.CostUsd })
                .GroupBy(m => new { m.Day, m.Model })
                .Select(g => new
                {
                    g.Key.Day, g.Key.Model, N = g.Sum(x => x.Messages), I = g.Sum(x => x.InputTokens), O = g.Sum(x => x.OutputTokens),
                    W = g.Sum(x => x.CacheCreationTokens), R = g.Sum(x => x.CacheReadTokens), C = g.Sum(x => x.CostUsd) ?? 0,
                })
                .OrderBy(g => g.Day).ThenBy(g => g.Model).ToListAsync();
            return rows.Select(g => new DailyModelRow(g.Day, g.Model, new Totals(g.N, g.I, g.O, g.W, g.R, g.C)));
        });

        api.MapGet("/usage/hourly", async (UsageDbContext db, int? days, string? folder, int? tzOffsetMinutes) =>
        {
            var offset = tzOffsetMinutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
            var rows = await Filter(db, folder, days ?? 30)
                .Select(m => new { Local = m.Timestamp.AddMinutes(offset), m.Messages, m.InputTokens, m.OutputTokens, m.CacheCreationTokens, m.CacheReadTokens, m.CostUsd })
                .GroupBy(m => new { m.Local.Date, m.Local.Hour })
                .Select(g => new
                {
                    g.Key.Date, g.Key.Hour, N = g.Sum(x => x.Messages), I = g.Sum(x => x.InputTokens), O = g.Sum(x => x.OutputTokens),
                    W = g.Sum(x => x.CacheCreationTokens), R = g.Sum(x => x.CacheReadTokens), C = g.Sum(x => x.CostUsd) ?? 0,
                })
                .OrderBy(g => g.Date).ThenBy(g => g.Hour).ToListAsync();
            return rows.Select(g => new HourlyRow(g.Date, g.Hour, new Totals(g.N, g.I, g.O, g.W, g.R, g.C)));
        });

        api.MapGet("/usage/breakdown", async (UsageDbContext db, string? by, int? days, string? folder, CancellationToken ct) =>
        {
            var q = Filter(db, folder, days);
            by = (by ?? "project").ToLowerInvariant();
            var grouped = by switch
            {
                "model" => q.GroupBy(m => m.Model ?? "(unknown)"),
                "session" => q.GroupBy(m => m.SessionId),
                "folder" => q.GroupBy(m => m.SourceFolder ?? "(imported)"),
                _ => q.GroupBy(m => m.Project),
            };
            var rows = await grouped.Select(g => new
            {
                g.Key, N = g.Sum(x => x.Messages), I = g.Sum(x => x.InputTokens), O = g.Sum(x => x.OutputTokens),
                W = g.Sum(x => x.CacheCreationTokens), R = g.Sum(x => x.CacheReadTokens), C = g.Sum(x => x.CostUsd) ?? 0,
                First = g.Min(x => x.First), Last = g.Max(x => x.Last),
            }).ToListAsync(ct);
            var prices = by == "model" ? await PriceList.LoadAsync(db, ct) : null;
            return rows.Select(g => new BreakdownRow(g.Key, new Totals(g.N, g.I, g.O, g.W, g.R, g.C), g.First, g.Last)
                {
                    Price = prices?.Find(g.Key, isFast: false),
                })
                .OrderByDescending(r => r.Totals.Total);
        });

        api.MapGet("/usage/recent", async (UsageDbContext db, int? take, string? folder) =>
            await db.UsageMessages.AsNoTracking()
                .Where(m => string.IsNullOrEmpty(folder) || m.SourceFolder == folder)
                .OrderByDescending(m => m.Timestamp)
                .Take(Math.Clamp(take ?? 50, 1, 500)).ToListAsync());

        api.MapGet("/status", async (UsageDbContext db, TranscriptWatcherService watcher) => new
        {
            watcher.Running,
            watcher.LastChangeUtc,
            watcher.LastIngestUtc,
            TrackedFiles = await db.TrackedFiles.CountAsync(),
            Messages = await db.UsageMessages.LongCountAsync(),
            Folders = await watcher.GetFolderStatusAsync(),
        });

        api.MapGet("/folders", (TranscriptWatcherService w) => w.GetFolderStatusAsync());

        api.MapPost("/folders", async (FolderRequest req, UsageDbContext db, TranscriptWatcherService w) =>
        {
            if (Validate(req.Path, out var path) is { } error) return Results.BadRequest(new { error });
            if (await db.WatchFolders.AnyAsync(f => f.Path == path))
                return Results.Conflict(new { error = "That folder is already in the list." });
            var folder = new WatchFolder { Path = path, Enabled = req.Enabled ?? true };
            db.WatchFolders.Add(folder);
            await db.SaveChangesAsync();
            await w.ReloadFoldersAsync();
            return Results.Ok(folder);
        });

        api.MapPut("/folders/{id:int}", async (int id, FolderRequest req, UsageDbContext db, TranscriptWatcherService w) =>
        {
            var folder = await db.WatchFolders.FindAsync(id);
            if (folder is null) return Results.NotFound();
            if (!string.IsNullOrWhiteSpace(req.Path))
            {
                if (Validate(req.Path, out var path) is { } error) return Results.BadRequest(new { error });
                if (await db.WatchFolders.AnyAsync(f => f.Path == path && f.Id != id))
                    return Results.Conflict(new { error = "That folder is already in the list." });
                folder.Path = path;
            }
            if (req.Enabled is { } enabled) folder.Enabled = enabled;
            await db.SaveChangesAsync();
            await w.ReloadFoldersAsync();
            return Results.Ok(folder);
        });

        api.MapDelete("/folders/{id:int}", async (int id, UsageDbContext db, TranscriptWatcherService w) =>
        {
            var n = await db.WatchFolders.Where(f => f.Id == id).ExecuteDeleteAsync();
            await w.ReloadFoldersAsync();
            return n == 0 ? Results.NotFound() : Results.NoContent();
        });

        api.MapPost("/folders/{id:int}/rescan", async (int id, UsageDbContext db, TranscriptWatcherService w) =>
        {
            var folder = await db.WatchFolders.FindAsync(id);
            if (folder is null) return Results.NotFound();
            await w.ScanFolderAsync(folder.Id, folder.Path);
            return Results.Accepted();
        });
    }

    /// <summary>Checks a folder path entered in the GUI.</summary>
    private static string? Validate(string? input, out string path)
    {
        path = "";
        if (string.IsNullOrWhiteSpace(input)) return "Enter a folder path.";
        try { path = TranscriptWatcherService.NormalizePath(input); }
        catch (Exception) { return "That is not a valid path."; }
        if (!Directory.Exists(path)) return $"Folder not found (or not visible to the tracker): {path}";
        try { Directory.EnumerateFileSystemEntries(path).FirstOrDefault(); }
        catch (UnauthorizedAccessException) { return $"The tracker has no permission to read {path}"; }
        return null;
    }

    /// <summary>Builds the usage query over usage rows and hourly totals for one watch folder and day range.</summary>
    private static IQueryable<UsageRow> Filter(UsageDbContext db, string? folder, int? days)
    {
        var q = db.UsageMessages.Select(m => new UsageRow
        {
            Timestamp = m.Timestamp, First = m.Timestamp, Last = m.Timestamp, SessionId = m.SessionId,
            Project = m.Project, Model = m.Model, SourceFolder = m.SourceFolder, Messages = 1,
            InputTokens = m.InputTokens, OutputTokens = m.OutputTokens,
            CacheCreationTokens = m.CacheCreationTokens, CacheReadTokens = m.CacheReadTokens, CostUsd = m.CostUsd,
        }).Concat(db.UsageHours.Select(h => new UsageRow
        {
            Timestamp = h.HourUtc, First = h.FirstUtc, Last = h.LastUtc, SessionId = h.SessionId,
            Project = h.Project, Model = h.Model, SourceFolder = h.SourceFolder, Messages = h.Messages,
            InputTokens = h.InputTokens, OutputTokens = h.OutputTokens,
            CacheCreationTokens = h.CacheCreationTokens, CacheReadTokens = h.CacheReadTokens, CostUsd = h.CostUsd,
        }));
        if (!string.IsNullOrEmpty(folder)) q = q.Where(m => m.SourceFolder == folder);
        if (days is > 0)
        {
            var since = DateTime.UtcNow.AddDays(-days.Value);
            q = q.Where(m => m.Timestamp >= since);
        }
        return q;
    }

    /// <summary>Loads the token totals of a usage query.</summary>
    private static async Task<Totals> Sum(IQueryable<UsageRow> q)
    {
        var t = await q.GroupBy(_ => 1).Select(g => new Totals(
            g.Sum(x => x.Messages), g.Sum(x => x.InputTokens), g.Sum(x => x.OutputTokens),
            g.Sum(x => x.CacheCreationTokens), g.Sum(x => x.CacheReadTokens), g.Sum(x => x.CostUsd) ?? 0)).FirstOrDefaultAsync();
        return t ?? new Totals(0, 0, 0, 0, 0, 0);
    }
}
