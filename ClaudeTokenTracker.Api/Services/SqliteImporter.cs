using System.Globalization;
using System.Text.RegularExpressions;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>The importer that copies usage rows from the old Python tracker's <c>usage.db</c>.</summary>
public static class SqliteImporter
{
    /// <summary>Saves the rows of an old <c>usage.db</c> that are not stored yet, tagged with one watch folder.</summary>
    public static async Task<(int Read, int Added)> ImportAsync(string sqlitePath, string sourceFolder, UsageDbContext db)
    {
        sourceFolder = TranscriptWatcherService.NormalizePath(sourceFolder);
        await using var con = new SqliteConnection($"Data Source={sqlitePath};Mode=ReadOnly");
        await con.OpenAsync();
        var cmd = con.CreateCommand();
        cmd.CommandText = """
            SELECT message_id, session_id, project, cwd, timestamp, model,
                   input_tokens, output_tokens, cache_create, cache_read, is_sidechain
            FROM messages
            """;
        var rows = new List<UsageMessage>();
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
            {
                DateTime.TryParse(r.IsDBNull(4) ? null : r.GetString(4), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var ts);
                rows.Add(new UsageMessage
                {
                    MessageKey = r.GetString(0),
                    SessionId = r.IsDBNull(1) ? "" : r.GetString(1),
                    Project = !r.IsDBNull(3) ? ProjectName(r.GetString(3)) : r.IsDBNull(2) ? "" : r.GetString(2),
                    Cwd = r.IsDBNull(3) ? null : r.GetString(3),
                    Timestamp = ts,
                    Model = r.IsDBNull(5) ? null : r.GetString(5),
                    InputTokens = r.GetInt64(6),
                    OutputTokens = r.GetInt64(7),
                    CacheCreationTokens = r.GetInt64(8),
                    CacheWrite1hTokens = r.GetInt64(8),
                    CacheReadTokens = r.GetInt64(9),
                    IsSidechain = r.GetInt64(10) == 1,
                    SourceFolder = sourceFolder,
                });
            }
        }

        int added = 0;
        var rolledUpUntil = await RetentionService.LoadRolledUpUntilAsync(db, default);
        var prices = await PriceList.LoadAsync(db, default);
        foreach (var chunk in rows.Chunk(500))
        {
            var keys = chunk.Select(x => x.MessageKey).ToList();
            var existing = (await db.UsageMessages.Where(m => keys.Contains(m.MessageKey))
                .Select(m => m.MessageKey).ToListAsync()).ToHashSet();
            var fresh = chunk.Where(x => !existing.Contains(x.MessageKey) && x.Timestamp >= rolledUpUntil).ToList();
            foreach (var m in fresh) m.CostUsd = prices.Cost(m);
            db.UsageMessages.AddRange(fresh);
            added += fresh.Count;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        return (rows.Count, added);
    }

    /// <summary>Returns the Claude Code project folder name of a working directory, as in <c>C--Users-me-source-Foo</c> for <c>C:\Users\me\source\Foo</c>.</summary>
    private static string ProjectName(string cwd) => Regex.Replace(cwd, "[^A-Za-z0-9]", "-");
}
