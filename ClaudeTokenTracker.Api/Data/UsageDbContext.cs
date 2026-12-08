using ClaudeTokenTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Data;

/// <summary>The database context that stores token usage, hourly usage totals, read positions and watch folders.</summary>
public class UsageDbContext(DbContextOptions<UsageDbContext> options) : DbContext(options)
{
    public DbSet<UsageMessage> UsageMessages => Set<UsageMessage>();
    public DbSet<UsageHour> UsageHours => Set<UsageHour>();
    public DbSet<TrackedFile> TrackedFiles => Set<TrackedFile>();
    public DbSet<WatchFolder> WatchFolders => Set<WatchFolder>();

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
    }
}
