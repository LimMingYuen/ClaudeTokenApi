using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Models;
using ClaudeTokenTracker.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClaudeTokenTracker.Api.Tests.Services;

/// <summary>Covers <see cref="RetentionService"/>.</summary>
public sealed class RetentionServiceTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly ServiceProvider services;
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"ctt-{Guid.NewGuid():N}");

    public RetentionServiceTests()
    {
        connection.Open();
        services = new ServiceCollection()
            .AddDbContext<UsageDbContext>(o => o.UseSqlite(connection))
            .BuildServiceProvider();
        using (var scope = services.CreateScope())
            scope.ServiceProvider.GetRequiredService<UsageDbContext>().Database.EnsureCreated();
        Directory.CreateDirectory(folder);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        services.Dispose();
        connection.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task Deletes_tracked_files_whose_transcript_is_missing()
    {
        var kept = Path.Combine(folder, "kept.jsonl");
        File.WriteAllText(kept, "");
        await using (var db = Db())
        {
            db.TrackedFiles.AddRange(
                new TrackedFile { PathHash = "kept", Path = kept },
                new TrackedFile { PathHash = "gone", Path = Path.Combine(folder, "gone.jsonl") });
            await db.SaveChangesAsync();
        }

        var (_, files) = await Service(usageDays: 0).PurgeAsync(default);

        Assert.Equal(1, files);
        await using var check = Db();
        Assert.Equal([kept], await check.TrackedFiles.Select(t => t.Path).ToListAsync());
    }

    [Fact]
    public async Task Rolls_usage_older_than_the_retention_into_hourly_totals()
    {
        var hour = new DateTime(DateTime.UtcNow.AddDays(-40).Ticks / TimeSpan.TicksPerHour * TimeSpan.TicksPerHour);
        await SaveMessages(
            ("a", hour.AddMinutes(5), "opus"),
            ("b", hour.AddMinutes(50), "opus"),
            ("c", hour.AddMinutes(20), "haiku"),
            ("d", hour.AddHours(1), "opus"),
            ("new", DateTime.UtcNow.AddDays(-29), "opus"));

        var (messages, _) = await Service(usageDays: 30).PurgeAsync(default);

        Assert.Equal(4, messages);
        await using var db = Db();
        Assert.Equal(["new"], await db.UsageMessages.Select(m => m.MessageKey).ToListAsync());
        var hours = await db.UsageHours.OrderBy(h => h.HourUtc).ThenBy(h => h.Model).ToListAsync();
        Assert.Equal(
            [(hour, "haiku", 1L, 1L), (hour, "opus", 2L, 2L), (hour.AddHours(1), "opus", 1L, 1L)],
            hours.Select(h => (h.HourUtc, h.Model!, h.Messages, h.InputTokens)));
        Assert.Equal(1.5m, hours[1].CostUsd);
        Assert.Equal(hour.AddMinutes(5), hours[1].FirstUtc);
        Assert.Equal(hour.AddMinutes(50), hours[1].LastUtc);
    }

    [Fact]
    public async Task Keeps_all_usage_when_the_retention_is_zero()
    {
        await SaveMessages(("old", DateTime.UtcNow.AddYears(-5), "opus"));

        var (messages, _) = await Service(usageDays: 0).PurgeAsync(default);

        Assert.Equal(0, messages);
        await using var db = Db();
        Assert.Equal(1, await db.UsageMessages.CountAsync());
        Assert.Empty(await db.UsageHours.ToListAsync());
    }

    /// <summary>Builds the service with the given usage retention, in days.</summary>
    private RetentionService Service(int usageDays) => new(
        services.GetRequiredService<IServiceScopeFactory>(),
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Retention:UsageDays"] = usageDays.ToString() })
            .Build(),
        NullLogger<RetentionService>.Instance);

    /// <summary>Saves one usage row of one input token costing 0.75 USD per key, timestamp and model.</summary>
    private async Task SaveMessages(params (string Key, DateTime Timestamp, string Model)[] rows)
    {
        await using var db = Db();
        db.UsageMessages.AddRange(rows.Select(r => new UsageMessage
        {
            MessageKey = r.Key, Timestamp = r.Timestamp, Model = r.Model, SessionId = "s", Project = "p",
            InputTokens = 1, CostUsd = 0.75m,
        }));
        await db.SaveChangesAsync();
    }

    /// <summary>Builds a database context on the shared in-memory connection.</summary>
    private UsageDbContext Db() =>
        new(new DbContextOptionsBuilder<UsageDbContext>().UseSqlite(connection).Options);
}
