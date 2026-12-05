using System.Collections.Concurrent;
using System.Threading.Channels;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Hubs;
using ClaudeTokenTracker.Api.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>One watch folder status as sent to the GUI.</summary>
public record FolderStatus(int Id, string Path, bool Enabled, bool Exists, bool Watching, DateTime? LastScanUtc);

/// <summary>The service that watches enabled folders and hands changed transcripts to <see cref="TranscriptIngestor"/>.</summary>
public class TranscriptWatcherService(
    IServiceScopeFactory scopes,
    TranscriptIngestor ingestor,
    IHubContext<UsageHub> hub,
    IConfiguration config,
    ILogger<TranscriptWatcherService> log) : BackgroundService
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(500);
    private readonly TimeSpan _rescanEvery = TimeSpan.FromMinutes(config.GetValue("Tracker:RescanMinutes", 5));

    /// <summary>Queued files, as file path to watch folder path.</summary>
    private readonly ConcurrentDictionary<string, string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Dictionary<int, (string Path, FileSystemWatcher Watcher)> _watchers = new();
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

    public bool Running { get; private set; }
    public DateTime? LastChangeUtc { get; private set; }
    public DateTime? LastIngestUtc { get; private set; }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await SeedFoldersAsync(ct);
        await ReloadFoldersAsync(ct);
        Running = true;

        using var rescan = new PeriodicTimer(_rescanEvery);
        _ = Task.Run(async () =>
        {
            while (await rescan.WaitForNextTickAsync(ct)) await RescanAllAsync(ct);
        }, ct);

        try
        {
            while (await _signal.Reader.WaitToReadAsync(ct))
            {
                _signal.Reader.TryRead(out _);
                await Task.Delay(Debounce, ct);
                await ProcessPendingAsync(ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Running = false;
            lock (_watchers) foreach (var w in _watchers.Values) w.Watcher.Dispose();
        }
    }

    /// <summary>Saves the usage of every queued file and sends the count of new rows over SignalR.</summary>
    private async Task ProcessPendingAsync(CancellationToken ct)
    {
        int added = 0;
        foreach (var file in _pending.Keys.ToList())
        {
            if (!_pending.TryRemove(file, out var folder)) continue;
            try { added += await ingestor.IngestFileAsync(file, folder, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Failed to ingest {File}", file);
            }
        }
        LastIngestUtc = DateTime.UtcNow;
        if (added > 0) await hub.Clients.All.SendAsync("usageUpdated", added, ct);
    }

    /// <summary>Updates the queue with one changed transcript file.</summary>
    private void Enqueue(string file, string folder)
    {
        if (!file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return;
        _pending[file] = folder;
        LastChangeUtc = DateTime.UtcNow;
        _signal.Writer.TryWrite(true);
    }

    /// <summary>Updates the queue with every transcript in one folder.</summary>
    public async Task ScanFolderAsync(int folderId, string folder, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*.jsonl",
                         new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                Enqueue(f, folder);
        }
        catch (Exception ex) { log.LogWarning(ex, "Scan of {Folder} failed", folder); }

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsageDbContext>();
        await db.WatchFolders.Where(w => w.Id == folderId)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.LastScanUtc, DateTime.UtcNow), ct);
    }

    /// <summary>Updates the queue with every transcript in every watched folder.</summary>
    private async Task RescanAllAsync(CancellationToken ct)
    {
        List<(int, string)> list;
        lock (_watchers) list = _watchers.Select(kv => (kv.Key, kv.Value.Path)).ToList();
        foreach (var (id, path) in list) await ScanFolderAsync(id, path, ct);
    }

    /// <summary>Updates the running watchers to match the enabled watch folders.</summary>
    public async Task ReloadFoldersAsync(CancellationToken ct = default)
    {
        await _reloadLock.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<UsageDbContext>();
            var wanted = await db.WatchFolders.AsNoTracking().Where(w => w.Enabled).ToListAsync(ct);
            var toScan = new List<WatchFolder>();

            lock (_watchers)
            {
                foreach (var id in _watchers.Keys.ToList())
                {
                    var w = wanted.FirstOrDefault(x => x.Id == id);
                    if (w is null || !string.Equals(w.Path, _watchers[id].Path, StringComparison.OrdinalIgnoreCase))
                    {
                        _watchers[id].Watcher.Dispose();
                        _watchers.Remove(id);
                        log.LogInformation("Stopped watching folder {Id}", id);
                    }
                }
                foreach (var w in wanted.Where(w => !_watchers.ContainsKey(w.Id)))
                {
                    var watcher = CreateWatcher(w);
                    if (watcher is null) continue;
                    _watchers[w.Id] = (w.Path, watcher);
                    toScan.Add(w);
                    log.LogInformation("Watching {Path}", w.Path);
                }
            }
            foreach (var w in toScan) await ScanFolderAsync(w.Id, w.Path, ct);
        }
        finally { _reloadLock.Release(); }
    }

    /// <summary>Starts a file watcher on one watch folder.</summary>
    private FileSystemWatcher? CreateWatcher(WatchFolder folder)
    {
        if (!Directory.Exists(folder.Path))
        {
            log.LogWarning("Watch folder does not exist: {Path}", folder.Path);
            return null;
        }
        var w = new FileSystemWatcher(folder.Path, "*.jsonl")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
        };
        w.Created += (_, e) => Enqueue(e.FullPath, folder.Path);
        w.Changed += (_, e) => Enqueue(e.FullPath, folder.Path);
        w.Renamed += (_, e) => Enqueue(e.FullPath, folder.Path);
        w.Error += (_, e) =>
        {
            log.LogWarning(e.GetException(), "Watcher error on {Path}; rescanning", folder.Path);
            _ = ScanFolderAsync(folder.Id, folder.Path);
        };
        w.EnableRaisingEvents = true;
        return w;
    }

    /// <summary>Saves the configured default folders into an empty watch folder table.</summary>
    private async Task SeedFoldersAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsageDbContext>();
        if (await db.WatchFolders.AnyAsync(ct)) return;
        var defaults = config.GetSection("Tracker:DefaultPaths").Get<string[]>() ?? [];
        foreach (var p in defaults.Select(NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase))
            db.WatchFolders.Add(new WatchFolder { Path = p });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Returns a folder path with quotes, environment variables and trailing separators resolved.</summary>
    public static string NormalizePath(string path) =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>Loads the status of every watch folder.</summary>
    public async Task<List<FolderStatus>> GetFolderStatusAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsageDbContext>();
        var folders = await db.WatchFolders.AsNoTracking().OrderBy(f => f.Id).ToListAsync(ct);
        lock (_watchers)
            return folders.Select(f => new FolderStatus(f.Id, f.Path, f.Enabled, Directory.Exists(f.Path),
                _watchers.ContainsKey(f.Id), f.LastScanUtc)).ToList();
    }
}
