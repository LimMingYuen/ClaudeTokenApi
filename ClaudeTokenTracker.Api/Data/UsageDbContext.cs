using ClaudeTokenTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Data;

/// <summary>The database context that stores token usage, hourly usage totals, model prices, read positions and watch folders.</summary>
public class UsageDbContext(DbContextOptions<UsageDbContext> options) : DbContext(options)
{
    public DbSet<UsageMessage> UsageMessages => Set<UsageMessage>();
    public DbSet<UsageHour> UsageHours => Set<UsageHour>();
    public DbSet<ModelPrice> ModelPrices => Set<ModelPrice>();
    public DbSet<TrackedFile> TrackedFiles => Set<TrackedFile>();
    public DbSet<WatchFolder> WatchFolders => Set<WatchFolder>();

    /// <inheritdoc />
    protected override void ConfigureConventions(ModelConfigurationBuilder b) =>
        b.Properties<decimal>().HavePrecision(19, 9);

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<UsageMessage>(e =>
        {
            e.HasIndex(x => x.MessageKey).IsUnique();
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.Project);
            e.HasIndex(x => x.SessionId);
            e.HasIndex(x => x.SourceFolder);
        });
        b.Entity<UsageHour>().HasIndex(x => x.HourUtc);
        b.Entity<TrackedFile>().HasIndex(x => x.PathHash).IsUnique();
        b.Entity<WatchFolder>().HasIndex(x => x.Path).IsUnique();
        b.Entity<ModelPrice>(e =>
        {
            e.HasIndex(x => new { x.Model, x.IsFast }).IsUnique();
            e.HasData(
                Price(1, "claude-fable-5-2", false, 8m, 40m, 0.20m),
                Price(2, "claude-mythos-5-2", false, 8m, 40m, 0.20m),
                Price(3, "claude-fable-5-1", false, 10m, 50m, 0.25m),
                Price(4, "claude-mythos-5-1", false, 10m, 50m, 0.25m),
                Price(5, "claude-fable-5", false, 10m, 50m, 1.00m),
                Price(6, "claude-opus-5-5", false, 4m, 20m, 0.20m),
                Price(7, "claude-opus-5", false, 5m, 25m, 0.50m),
                Price(8, "claude-opus-4-8", false, 5m, 25m, 0.50m),
                Price(9, "claude-opus-4-7", false, 5m, 25m, 0.50m),
                Price(10, "claude-opus-4-6", false, 5m, 25m, 0.50m),
                Price(11, "claude-sonnet-5-5", false, 2m, 10m, 0.10m),
                Price(12, "claude-sonnet-5", false, 2m, 10m, 0.20m),
                Price(13, "claude-sonnet-4-6", false, 3m, 15m, 0.30m),
                Price(14, "claude-haiku-5-5", false, 0.10m, 0.50m, 0.01m),
                Price(15, "claude-haiku-4-5", false, 1m, 5m, 0.10m),
                Price(16, "claude-opus-5-5", true, 8m, 40m, 0.40m),
                Price(17, "claude-fable-5-2", true, 16m, 80m, 0.40m),
                Price(18, "claude-mythos-5-2", true, 16m, 80m, 0.40m),
                Price(19, "claude-opus-5", true, 10m, 50m, 1.00m),
                Price(20, "claude-opus-5-6", false, 4m, 20m, 0.20m),
                Price(21, "claude-sonnet-5-6", false, 2m, 10m, 0.10m),
                Price(22, "claude-opus-5-6", true, 8m, 40m, 0.40m));
        });
    }

    /// <summary>Builds a list price with 5-minute cache writes at 1.25 times and 1-hour writes at 2 times the input price.</summary>
    private static ModelPrice Price(int id, string model, bool isFast, decimal input, decimal output, decimal cacheRead) => new()
    {
        Id = id, Model = model, IsFast = isFast, InputPerMTok = input, OutputPerMTok = output,
        CacheWrite5mPerMTok = input * 1.25m, CacheWrite1hPerMTok = input * 2m, CacheReadPerMTok = cacheRead,
    };
}
