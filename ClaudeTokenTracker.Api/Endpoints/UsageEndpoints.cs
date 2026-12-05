using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Models;
using ClaudeTokenTracker.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Endpoints;

/// <summary>One set of token totals as sent to the GUI.</summary>
public record Totals(long Messages, long Input, long Output, long CacheWrite, long CacheRead)
{
    public long Total => Input + Output + CacheWrite + CacheRead;
}

/// <summary>One usage summary as sent to the GUI.</summary>
public record Summary(Totals AllTime, Totals Today, Totals Last7Days, Totals Last30Days, DateTime? FirstSeen, DateTime? LastSeen);

/// <summary>One day of token totals as sent to the GUI.</summary>
public record DailyRow(DateTime Day, Totals Totals);

/// <summary>One local hour of token totals as sent to the GUI.</summary>
public record HourlyRow(DateTime Day, int Hour, Totals Totals);

/// <summary>One breakdown group as sent to the GUI.</summary>
public record BreakdownRow(string Key, Totals Totals, DateTime First, DateTime Last);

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
                await q.MinAsync(m => (DateTime?)m.Timestamp),
                await q.MaxAsync(m => (DateTime?)m.Timestamp));
        });

        api.MapGet("/usage/daily", async (UsageDbContext db, int? days, string? folder, int? tzOffsetMinutes) =>
        {
            var offset = tzOffsetMinutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
            var rows = await Filter(db, folder, days ?? 30)
                .Select(m => new { Day = m.Timestamp.AddMinutes(offset).Date, m.InputTokens, m.OutputTokens, m.CacheCreationTokens, m.CacheReadTokens })
                .GroupBy(m => m.Day)
                .Select(g => new
                {
                    g.Key, N = g.LongCount(), I = g.Sum(x => x.InputTokens), O = g.Sum(x => x.OutputTokens),
                    W = g.Sum(x => x.CacheCreationTokens), R = g.Sum(x => x.CacheReadTokens),
                })
                .OrderBy(g => g.Key).ToListAsync();
            return rows.Select(g => new DailyRow(g.Key, new Totals(g.N, g.I, g.O, g.W, g.R)));
        });

        api.MapGet("/usage/hourly", async (UsageDbContext db, int? days, string? folder, int? tzOffsetMinutes) =>
        {
            var offset = tzOffsetMinutes ?? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
            var rows = await Filter(db, folder, days ?? 30)
                .Select(m => new { Local = m.Timestamp.AddMinutes(offset), m.InputTokens, m.OutputTokens, m.CacheCreationTokens, m.CacheReadTokens })
                .GroupBy(m => new { m.Local.Date, m.Local.Hour })
                .Select(g => new
                {
                    g.Key.Date, g.Key.Hour, N = g.LongCount(), I = g.Sum(x => x.InputTokens), O = g.Sum(x => x.OutputTokens),
                    W = g.Sum(x => x.CacheCreationTokens), R = g.Sum(x => x.CacheReadTokens),
                })
                .OrderBy(g => g.Date).ThenBy(g => g.Hour).ToListAsync();
            return rows.Select(g => new HourlyRow(g.Date, g.Hour, new Totals(g.N, g.I, g.O, g.W, g.R)));
        });

        api.MapGet("/usage/breakdown", async (UsageDbContext db, string? by, int? days, string? folder) =>
        {
            var q = Filter(db, folder, days);
            var grouped = (by ?? "project").ToLowerInvariant() switch
            {
                "model" => q.GroupBy(m => m.Model ?? "(unknown)"),
                "session" => q.GroupBy(m => m.SessionId),
                "folder" => q.GroupBy(m => m.SourceFolder ?? "(imported)"),
                _ => q.GroupBy(m => m.Project),
            };
            var rows = await grouped.Select(g => new
            {
                g.Key, N = g.LongCount(), I = g.Sum(x => x.InputTokens), O = g.Sum(x => x.OutputTokens),
                W = g.Sum(x => x.CacheCreationTokens), R = g.Sum(x => x.CacheReadTokens),
                First = g.Min(x => x.Timestamp), Last = g.Max(x => x.Timestamp),
            }).ToListAsync();
            return rows.Select(g => new BreakdownRow(g.Key, new Totals(g.N, g.I, g.O, g.W, g.R), g.First, g.Last))
                .OrderByDescending(r => r.Totals.Total);
        });

        api.MapGet("/usage/recent", async (UsageDbContext db, int? take, string? folder) =>
            await Filter(db, folder, null).OrderByDescending(m => m.Timestamp)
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

    /// <summary>Builds the usage query for one watch folder and day range.</summary>
    private static IQueryable<UsageMessage> Filter(UsageDbContext db, string? folder, int? days)
    {
        var q = db.UsageMessages.AsNoTracking();
        if (!string.IsNullOrEmpty(folder)) q = q.Where(m => m.SourceFolder == folder);
        if (days is > 0)
        {
            var since = DateTime.UtcNow.AddDays(-days.Value);
            q = q.Where(m => m.Timestamp >= since);
        }
        return q;
    }

    /// <summary>Loads the token totals of a usage query.</summary>
    private static async Task<Totals> Sum(IQueryable<UsageMessage> q)
    {
        var t = await q.GroupBy(_ => 1).Select(g => new Totals(
            g.LongCount(), g.Sum(x => x.InputTokens), g.Sum(x => x.OutputTokens),
            g.Sum(x => x.CacheCreationTokens), g.Sum(x => x.CacheReadTokens))).FirstOrDefaultAsync();
        return t ?? new Totals(0, 0, 0, 0, 0);
    }
}
