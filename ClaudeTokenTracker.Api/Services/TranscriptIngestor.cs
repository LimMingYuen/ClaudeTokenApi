using System.Security.Cryptography;
using System.Text;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>The service that stores the usage in the unread part of a transcript file.</summary>
public class TranscriptIngestor(IServiceScopeFactory scopes, ILogger<TranscriptIngestor> log)
{
    /// <summary>Returns the SHA-256 hex of a lower-cased full path.</summary>
    public static string HashPath(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())));

    /// <summary>Saves the new usage rows of one transcript file and returns their count.</summary>
    public async Task<int> IngestFileAsync(string filePath, string? sourceFolder, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsageDbContext>();

        var hash = HashPath(filePath);
        var tracked = await db.TrackedFiles.FirstOrDefaultAsync(t => t.PathHash == hash, ct);
        long offset = tracked?.Offset ?? 0;

        byte[] data;
        try
        {
            await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
            if (fs.Length < offset) offset = 0;
            if (fs.Length == offset) return 0;
            fs.Seek(offset, SeekOrigin.Begin);
            data = new byte[fs.Length - offset];
            await fs.ReadExactlyAsync(data, ct);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return 0;
        }
        catch (IOException ex)
        {
            log.LogDebug(ex, "Could not read {File} yet; will retry on the next change", filePath);
            return 0;
        }

        int end = Array.LastIndexOf(data, (byte)'\n') + 1;
        var parsed = new Dictionary<string, UsageMessage>();
        int start = 0;
        for (int i = 0; i < end; i++)
        {
            if (data[i] != (byte)'\n') continue;
            var msg = TranscriptParser.Parse(data.AsSpan(start, i - start).TrimEnd((byte)'\r'), filePath);
            if (msg is not null && !parsed.ContainsKey(msg.MessageKey))
            {
                msg.SourceFolder = sourceFolder;
                parsed[msg.MessageKey] = msg;
            }
            start = i + 1;
        }

        int added = 0;
        var rolledUpUntil = await RetentionService.LoadRolledUpUntilAsync(db, ct);
        var prices = await PriceList.LoadAsync(db, ct);
        foreach (var chunk in parsed.Keys.Chunk(500))
        {
            var existing = await db.UsageMessages.Where(m => chunk.Contains(m.MessageKey))
                .Select(m => m.MessageKey).ToListAsync(ct);
            var fresh = chunk.Except(existing).Select(k => parsed[k]).Where(m => m.Timestamp >= rolledUpUntil).ToList();
            foreach (var m in fresh) m.CostUsd = prices.Cost(m);
            db.UsageMessages.AddRange(fresh);
            added += fresh.Count;
        }

        if (tracked is null)
        {
            tracked = new TrackedFile { PathHash = hash, Path = filePath };
            db.TrackedFiles.Add(tracked);
        }
        tracked.Offset = offset + end;
        tracked.LastSeenUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        if (added > 0) log.LogInformation("Stored {Count} new messages from {File}", added, filePath);
        return added;
    }
}
