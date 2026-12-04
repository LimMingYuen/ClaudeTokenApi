using ClaudeTokenTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Data;

public class UsageDbContext(DbContextOptions<UsageDbContext> options) : DbContext(options)
{
    public DbSet<UsageMessage> UsageMessages => Set<UsageMessage>();
    public DbSet<TrackedFile> TrackedFiles => Set<TrackedFile>();
    public DbSet<WatchFolder> WatchFolders => Set<WatchFolder>();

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
