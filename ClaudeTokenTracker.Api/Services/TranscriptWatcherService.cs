using System.Collections.Concurrent;
using System.Threading.Channels;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Hubs;
using ClaudeTokenTracker.Api.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Services;

public record FolderStatus(int Id, string Path, bool Enabled, bool Exists, bool Watching, DateTime? LastScanUtc);

/// <summary>
/// Keeps one FileSystemWatcher per enabled watch folder. Every change to a *.jsonl file
/// is queued, debounced, and handed to the ingestor. Also scans everything at startup,
/// every few minutes, and whenever a watcher reports an error (buffer overflow).
/// </summary>
public class TranscriptWatcherService(
    IServiceScopeFactory scopes,
    TranscriptIngestor ingestor,
    IHubContext<UsageHub> hub,
    IConfiguration config,
    ILogger<TranscriptWatcherService> log) : BackgroundService
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(500);
    private readonly TimeSpan _rescanEvery = TimeSpan.FromMinutes(config.GetValue("Tracker:RescanMinutes", 5));

    private readonly ConcurrentDictionary<string, string> _pending = new(StringComparer.OrdinalIgnoreCase); // file -> folder
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Dictionary<int, (string Path, FileSystemWatcher Watcher)> _watchers = new();
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

    public bool Running { get; private set; }
    public DateTime? LastChangeUtc { get; private set; }
    public DateTime? LastIngestUtc { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await SeedFoldersAsync(ct);
        await ReloadFoldersAsync(ct);   // also queues a full scan of each folder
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
                await Task.Delay(Debounce, ct); // let a burst of writes settle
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

    private void Enqueue(string file, string folder)
    {
        if (!file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return;
        _pending[file] = folder;
        LastChangeUtc = DateTime.UtcNow;
        _signal.Writer.TryWrite(true);
    }

    /// <summary>Queue every transcript in a folder (cheap: unchanged files are skipped by offset).</summary>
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

    private async Task RescanAllAsync(CancellationToken ct)
    {
        List<(int, string)> list;
        lock (_watchers) list = _watchers.Select(kv => (kv.Key, kv.Value.Path)).ToList();
        foreach (var (id, path) in list) await ScanFolderAsync(id, path, ct);
    }

    /// <summary>Sync the running watchers with the WatchFolders table. Call after any folder change.</summary>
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

    public static string NormalizePath(string path) =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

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
