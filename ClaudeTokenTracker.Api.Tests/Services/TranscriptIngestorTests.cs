using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Models;
using ClaudeTokenTracker.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClaudeTokenTracker.Api.Tests.Services;

/// <summary>Covers <see cref="TranscriptIngestor"/>.</summary>
public sealed class TranscriptIngestorTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly ServiceProvider services;
    private readonly TranscriptIngestor ingestor;
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"ctt-{Guid.NewGuid():N}");
    private readonly string file;

    public TranscriptIngestorTests()
    {
        connection.Open();
        services = new ServiceCollection()
            .AddDbContext<UsageDbContext>(o => o.UseSqlite(connection))
            .BuildServiceProvider();
        using (var scope = services.CreateScope())
            scope.ServiceProvider.GetRequiredService<UsageDbContext>().Database.EnsureCreated();
        ingestor = new TranscriptIngestor(services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TranscriptIngestor>.Instance);
        Directory.CreateDirectory(folder);
        file = Path.Combine(folder, "session.jsonl");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        services.Dispose();
        connection.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task Stores_each_assistant_line_and_records_the_read_position()
    {
        Append(Assistant("a") + """{"type":"user","message":{"content":"hi"}}""" + "\n" + Assistant("b"));

        var added = await ingestor.IngestFileAsync(file, folder, default);

        Assert.Equal(2, added);
        Assert.Equal(["a:r", "b:r"], await LoadKeys());
        Assert.Equal(new FileInfo(file).Length, await LoadOffset());
        await using var db = Db();
        Assert.All(await db.UsageMessages.ToListAsync(), m => Assert.Equal(folder, m.SourceFolder));
    }

    [Fact]
    public async Task Stores_the_list_price_of_each_row()
    {
        Append("""{"type":"assistant","requestId":"r","message":{"id":"a","model":"claude-opus-5-5","usage":{"output_tokens":1000000}}}""" + "\n");

        await ingestor.IngestFileAsync(file, folder, default);

        await using var db = Db();
        Assert.Equal(20m, (await db.UsageMessages.SingleAsync()).CostUsd);
    }

    [Fact]
    public async Task Reads_only_lines_added_since_the_last_call()
    {
        Append(Assistant("a"));
        await ingestor.IngestFileAsync(file, folder, default);
        Append(Assistant("b"));

        var added = await ingestor.IngestFileAsync(file, folder, default);

        Assert.Equal(1, added);
        Assert.Equal(["a:r", "b:r"], await LoadKeys());
    }

    [Fact]
    public async Task Returns_zero_when_the_file_has_not_grown()
    {
        Append(Assistant("a"));
        await ingestor.IngestFileAsync(file, folder, default);

        Assert.Equal(0, await ingestor.IngestFileAsync(file, folder, default));
    }

    [Fact]
    public async Task Leaves_an_unfinished_last_line_for_the_next_call()
    {
        var first = Assistant("a");
        var second = Assistant("b");
        Append(first + second[..20]);

        Assert.Equal(1, await ingestor.IngestFileAsync(file, folder, default));
        Assert.Equal(first.Length, await LoadOffset());

        Append(second[20..]);

        Assert.Equal(1, await ingestor.IngestFileAsync(file, folder, default));
        Assert.Equal(["a:r", "b:r"], await LoadKeys());
    }

    [Fact]
    public async Task Stores_a_repeated_message_key_once()
    {
        Append(Assistant("a") + Assistant("a"));
        var firstCall = await ingestor.IngestFileAsync(file, folder, default);
        Append(Assistant("a"));

        var secondCall = await ingestor.IngestFileAsync(file, folder, default);

        Assert.Equal(1, firstCall);
        Assert.Equal(0, secondCall);
        Assert.Equal(["a:r"], await LoadKeys());
    }

    [Fact]
    public async Task Reads_from_the_start_when_the_file_shrinks()
    {
        Append(Assistant("a") + Assistant("b"));
        await ingestor.IngestFileAsync(file, folder, default);
        File.WriteAllText(file, Assistant("c"));

        var added = await ingestor.IngestFileAsync(file, folder, default);

        Assert.Equal(1, added);
        Assert.Equal(["a:r", "b:r", "c:r"], await LoadKeys());
        Assert.Equal(new FileInfo(file).Length, await LoadOffset());
    }

    [Fact]
    public async Task Returns_zero_for_a_missing_file()
    {
        var added = await ingestor.IngestFileAsync(file, folder, default);

        Assert.Equal(0, added);
        await using var db = Db();
        Assert.Empty(await db.TrackedFiles.ToListAsync());
    }

    [Fact]
    public async Task Skips_lines_from_hours_already_rolled_up()
    {
        await using (var db = Db())
        {
            db.UsageHours.Add(new UsageHour { HourUtc = new DateTime(2026, 1, 1, 10, 0, 0) });
            await db.SaveChangesAsync();
        }
        Append(Timed("in", "2026-01-01T10:59:00Z") + Timed("after", "2026-01-01T11:00:00Z"));

        var added = await ingestor.IngestFileAsync(file, folder, default);

        Assert.Equal(1, added);
        Assert.Equal(["after:r"], await LoadKeys());
    }

    /// <summary>Returns one newline-terminated assistant transcript line for a message id.</summary>
    private static string Assistant(string id) =>
        """{"type":"assistant","requestId":"r","message":{"id":""" + $"\"{id}\"" + ""","usage":{"input_tokens":1}}}""" + "\n";

    /// <summary>Returns one newline-terminated assistant transcript line for a message id and ISO 8601 timestamp.</summary>
    private static string Timed(string id, string timestamp) =>
        """{"type":"assistant","requestId":"r","timestamp":""" + $"\"{timestamp}\"" + ""","message":{"id":""" + $"\"{id}\"" + ""","usage":{"input_tokens":1}}}""" + "\n";

    /// <summary>Saves text to the end of the transcript file.</summary>
    private void Append(string text) => File.AppendAllText(file, text);

    /// <summary>Builds a database context on the shared in-memory connection.</summary>
    private UsageDbContext Db() =>
        new(new DbContextOptionsBuilder<UsageDbContext>().UseSqlite(connection).Options);

    /// <summary>Loads the stored message keys in order.</summary>
    private async Task<List<string>> LoadKeys()
    {
        await using var db = Db();
        return await db.UsageMessages.Select(m => m.MessageKey).OrderBy(k => k).ToListAsync();
    }

    /// <summary>Loads the read position recorded for the transcript file.</summary>
    private async Task<long> LoadOffset()
    {
        await using var db = Db();
        return (await db.TrackedFiles.SingleAsync()).Offset;
    }
}
