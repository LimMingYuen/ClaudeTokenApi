using System.Security.Cryptography;
using System.Text;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>Reads the part of a transcript that has not been read yet and stores its usage.</summary>
public class TranscriptIngestor(IServiceScopeFactory scopes, ILogger<TranscriptIngestor> log)
{
    public static string HashPath(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())));

    /// <returns>Number of new usage rows stored.</returns>
    public async Task<int> IngestFileAsync(string filePath, string? sourceFolder, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsageDbContext>();

        var hash = HashPath(filePath);
        var tracked = await db.TrackedFiles.FindAsync([hash], ct);
        long offset = tracked?.Offset ?? 0;

        byte[] data;
        try
        {
            // Claude Code may still be writing (or deleting) the file: share everything.
            await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
            if (fs.Length < offset) offset = 0;          // file was rewritten: read it again (rows dedupe)
            if (fs.Length == offset) return 0;
            fs.Seek(offset, SeekOrigin.Begin);
            data = new byte[fs.Length - offset];
            await fs.ReadExactlyAsync(data, ct);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return 0; // deleted before we got to it
        }
        catch (IOException ex)
        {
            log.LogDebug(ex, "Could not read {File} yet; will retry on the next change", filePath);
            return 0;
        }

        // Only consume complete lines; a half-written last line is read next time.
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
        foreach (var chunk in parsed.Keys.Chunk(500))
        {
            var existing = await db.UsageMessages.Where(m => chunk.Contains(m.MessageKey))
                .Select(m => m.MessageKey).ToListAsync(ct);
            var fresh = chunk.Except(existing).Select(k => parsed[k]).ToList();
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
