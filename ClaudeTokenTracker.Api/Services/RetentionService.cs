using System.Data;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>The service that deletes read positions of vanished transcripts and rolls usage rows past their retention into hourly totals, daily.</summary>
public class RetentionService(
    IServiceScopeFactory scopes,
    IConfiguration config,
    ILogger<RetentionService> log) : BackgroundService
{
    private static readonly TimeSpan RunEvery = TimeSpan.FromDays(1);

    /// <summary>Usage retention, in days, with 0 keeping every row.</summary>
    private readonly int _usageDays = config.GetValue("Retention:UsageDays", 0);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(RunEvery);
        do
        {
            try { await PurgeAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Retention sweep failed; retrying in {Interval}", RunEvery);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>Deletes tracked files whose transcript is missing and rolls usage rows older than the retention into hourly totals, returning both counts.</summary>
    public async Task<(int Messages, int Files)> PurgeAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsageDbContext>();

        var tracked = await db.TrackedFiles.AsNoTracking().Select(t => new { t.Id, t.Path }).ToListAsync(ct);
        var gone = tracked.Where(t => !File.Exists(t.Path)).Select(t => t.Id).ToList();
        int files = 0;
        foreach (var chunk in gone.Chunk(500))
            files += await db.TrackedFiles.Where(t => chunk.Contains(t.Id)).ExecuteDeleteAsync(ct);

        int messages = _usageDays > 0 ? await RollUpAsync(db, ct) : 0;

        if (files + messages > 0)
            log.LogInformation("Retention sweep rolled up {Messages} usage rows and deleted {Files} tracked files", messages, files);
        return (messages, files);
    }

    /// <summary>Saves the hourly totals of usage rows older than the retention and deletes those rows, returning their count.</summary>
    private async Task<int> RollUpAsync(UsageDbContext db, CancellationToken ct)
    {
        var start = DateTime.UtcNow.AddDays(-_usageDays);
        var cutoff = new DateTime(start.Year, start.Month, start.Day, start.Hour, 0, 0, DateTimeKind.Utc);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var hours = await db.UsageMessages.Where(m => m.Timestamp < cutoff)
            .GroupBy(m => new { m.Timestamp.Date, m.Timestamp.Hour, m.SessionId, m.Project, m.Model, m.SourceFolder })
            .Select(g => new
            {
                g.Key, N = g.LongCount(), I = g.Sum(x => x.InputTokens), O = g.Sum(x => x.OutputTokens),
                W = g.Sum(x => x.CacheCreationTokens), R = g.Sum(x => x.CacheReadTokens), C = g.Sum(x => x.CostUsd),
                First = g.Min(x => x.Timestamp), Last = g.Max(x => x.Timestamp),
            }).ToListAsync(ct);
        db.UsageHours.AddRange(hours.Select(h => new UsageHour
        {
            HourUtc = h.Key.Date.AddHours(h.Key.Hour), SessionId = h.Key.SessionId, Project = h.Key.Project,
            Model = h.Key.Model, SourceFolder = h.Key.SourceFolder, Messages = h.N, InputTokens = h.I,
            OutputTokens = h.O, CacheCreationTokens = h.W, CacheReadTokens = h.R, CostUsd = h.C, FirstUtc = h.First, LastUtc = h.Last,
        }));
        await db.SaveChangesAsync(ct);
        var deleted = await db.UsageMessages.Where(m => m.Timestamp < cutoff).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        return deleted;
    }

    /// <summary>Loads the UTC time before which usage is kept only as hourly totals, or <see cref="DateTime.MinValue"/> before the first roll-up.</summary>
    public static async Task<DateTime> LoadRolledUpUntilAsync(UsageDbContext db, CancellationToken ct) =>
        await db.UsageHours.MaxAsync(h => (DateTime?)h.HourUtc, ct) is { } last ? last.AddHours(1) : DateTime.MinValue;
}
