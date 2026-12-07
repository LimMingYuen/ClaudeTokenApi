using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Tests.Services;

/// <summary>Covers <see cref="SqliteImporter"/>.</summary>
public sealed class SqliteImporterTests : IDisposable
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"ctt-{Guid.NewGuid():N}");
    private readonly string usageDb;

    public SqliteImporterTests()
    {
        connection.Open();
        using (var db = Db()) db.Database.EnsureCreated();
        Directory.CreateDirectory(folder);
        usageDb = Path.Combine(folder, "usage.db");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        connection.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task Tags_rows_with_the_watch_folder_and_names_the_project_from_the_working_directory()
    {
        SaveOldRows(("a", "subagents", @"C:\Users\me\source\PENTA-SMC-AMR"), ("b", "C--Users-me-source-Foo", @"C:\Users\me\source\Foo"));

        await using var db = Db();
        var (read, added) = await SqliteImporter.ImportAsync(usageDb, folder + Path.DirectorySeparatorChar, db);

        Assert.Equal((2, 2), (read, added));
        var rows = await db.UsageMessages.OrderBy(m => m.MessageKey).ToListAsync();
        Assert.Equal(["C--Users-me-source-PENTA-SMC-AMR", "C--Users-me-source-Foo"], rows.Select(m => m.Project));
        Assert.All(rows, m => Assert.Equal(folder, m.SourceFolder));
    }

    [Fact]
    public async Task Keeps_the_old_project_name_when_the_working_directory_is_missing()
    {
        SaveOldRows(("a", "C--Users-me-source-Foo", null));

        await using var db = Db();
        await SqliteImporter.ImportAsync(usageDb, folder, db);

        Assert.Equal("C--Users-me-source-Foo", (await db.UsageMessages.SingleAsync()).Project);
    }

    /// <summary>Saves rows into a <c>usage.db</c> laid out like the old Python tracker's.</summary>
    private void SaveOldRows(params (string Id, string Project, string? Cwd)[] rows)
    {
        using var con = new SqliteConnection($"Data Source={usageDb};Pooling=False");
        con.Open();
        var create = con.CreateCommand();
        create.CommandText = """
            CREATE TABLE messages (message_id TEXT, session_id TEXT, project TEXT, cwd TEXT, timestamp TEXT, model TEXT,
                input_tokens INTEGER, output_tokens INTEGER, cache_create INTEGER, cache_read INTEGER, is_sidechain INTEGER)
            """;
        create.ExecuteNonQuery();
        foreach (var (id, project, cwd) in rows)
        {
            var insert = con.CreateCommand();
            insert.CommandText = """
                INSERT INTO messages VALUES ($id, 's', $project, $cwd, '2026-12-04T10:00:00Z', 'claude', 1, 2, 3, 4, 0)
                """;
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$project", project);
            insert.Parameters.AddWithValue("$cwd", (object?)cwd ?? DBNull.Value);
            insert.ExecuteNonQuery();
        }
    }

    /// <summary>Builds a context on the shared in-memory database.</summary>
    private UsageDbContext Db() => new(new DbContextOptionsBuilder<UsageDbContext>().UseSqlite(connection).Options);
}
