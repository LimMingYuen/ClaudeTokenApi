using ClaudeTokenTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Data;

/// <summary>The database context that stores token usage, read positions and watch folders.</summary>
public class UsageDbContext(DbContextOptions<UsageDbContext> options) : DbContext(options)
{
    public DbSet<UsageMessage> UsageMessages => Set<UsageMessage>();
    public DbSet<TrackedFile> TrackedFiles => Set<TrackedFile>();
    public DbSet<WatchFolder> WatchFolders => Set<WatchFolder>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<UsageMessage>(e =>
        {
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.Project);
            e.HasIndex(x => x.SessionId);
            e.HasIndex(x => x.SourceFolder);
        });
        b.Entity<WatchFolder>().HasIndex(x => x.Path).IsUnique();
    }
}
