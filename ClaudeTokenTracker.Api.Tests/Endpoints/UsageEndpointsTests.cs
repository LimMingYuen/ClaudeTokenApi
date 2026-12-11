using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Endpoints;
using ClaudeTokenTracker.Api.Models;
using ClaudeTokenTracker.Api.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClaudeTokenTracker.Api.Tests.Endpoints;

/// <summary>Covers <see cref="UsageEndpoints"/>.</summary>
public sealed class UsageEndpointsTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly string root = Path.Combine(Path.GetTempPath(), $"ctt-{Guid.NewGuid():N}");
    private readonly DateTime now = DateTime.UtcNow;
    private WebApplication app = null!;
    private HttpClient client = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        Directory.CreateDirectory(Path.Combine(root, "a"));
        Directory.CreateDirectory(Path.Combine(root, "b"));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<UsageDbContext>(o => o.UseSqlite(connection));
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<TranscriptIngestor>();
        builder.Services.AddSingleton<TranscriptWatcherService>();
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new UtcDateTimeConverter()));

        app = builder.Build();
        app.MapUsageApi();
        await using (var db = Db()) await db.Database.EnsureCreatedAsync();
        await app.StartAsync();
        client = app.GetTestClient();
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await using (var db = Db()) await db.WatchFolders.ExecuteDeleteAsync();
        await app.Services.GetRequiredService<TranscriptWatcherService>().ReloadFoldersAsync();
        client.Dispose();
        await app.DisposeAsync();
        await connection.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    // ── Usage ──

    [Fact]
    public async Task Summary_totals_each_time_window()
    {
        await SaveAsync(
            Message("today", now, 1),
            Message("week", now.AddDays(-3), 2),
            Message("month", now.AddDays(-20), 3),
            Message("old", now.AddDays(-100), 4));

        var summary = await client.GetFromJsonAsync<Summary>("/api/usage/summary");

        Assert.NotNull(summary);
        Assert.Equal(new Totals(1, 1, 10, 100, 1000, 0.5m), summary.Today);
        Assert.Equal(new Totals(2, 3, 30, 300, 3000, 1.5m), summary.Last7Days);
        Assert.Equal(new Totals(3, 6, 60, 600, 6000, 3m), summary.Last30Days);
        Assert.Equal(new Totals(4, 10, 100, 1000, 10000, 5m), summary.AllTime);
        Assert.Equal(11110, summary.AllTime.Total);
        Assert.Equal(now.AddDays(-100), summary.FirstSeen);
        Assert.Equal(now, summary.LastSeen);
    }

    [Fact]
    public async Task Summary_is_zero_on_an_empty_database()
    {
        var summary = await client.GetFromJsonAsync<Summary>("/api/usage/summary");

        Assert.NotNull(summary);
        Assert.Equal(new Totals(0, 0, 0, 0, 0, 0), summary.AllTime);
        Assert.Null(summary.FirstSeen);
        Assert.Null(summary.LastSeen);
    }

    [Fact]
    public async Task Summary_counts_only_the_chosen_folder()
    {
        await SaveAsync(Message("a", now, 1, folder: @"C:\a"), Message("b", now, 2, folder: @"C:\b"));

        var summary = await client.GetFromJsonAsync<Summary>("/api/usage/summary?folder=C:%5Cb");

        Assert.Equal(new Totals(1, 2, 20, 200, 2000, 1m), summary?.AllTime);
    }

    [Fact]
    public async Task Daily_groups_by_local_day_using_the_time_zone_offset()
    {
        var day = now.Date.AddDays(-2);
        await SaveAsync(
            Message("early", day.AddHours(1), 1),
            Message("late", day.AddHours(23), 2),
            Message("old", now.AddDays(-40), 4));

        var utc = await client.GetFromJsonAsync<List<DailyRow>>("/api/usage/daily?days=30&tzOffsetMinutes=0");
        var plusTwo = await client.GetFromJsonAsync<List<DailyRow>>("/api/usage/daily?days=30&tzOffsetMinutes=120");

        var utcRow = Assert.Single(utc!);
        Assert.Equal(day, utcRow.Day);
        Assert.Equal(new Totals(2, 3, 30, 300, 3000, 1.5m), utcRow.Totals);
        Assert.Equal([(day, 1L), (day.AddDays(1), 2L)], plusTwo!.Select(r => (r.Day, r.Totals.Input)));
    }

    [Fact]
    public async Task Daily_models_groups_by_local_day_and_model()
    {
        var day = now.Date.AddDays(-2);
        await SaveAsync(
            Message("a", day.AddHours(1), 1, model: "opus"),
            Message("b", day.AddHours(2), 2, model: "opus"),
            Message("c", day.AddHours(3), 4, model: "haiku"),
            Message("d", day.AddHours(23), 8),
            Message("old", now.AddDays(-40), 16, model: "opus"));

        var rows = await client.GetFromJsonAsync<List<DailyModelRow>>("/api/usage/daily/models?days=30&tzOffsetMinutes=120");

        Assert.Equal(
            [(day, "haiku", 4L), (day, "opus", 3L), (day.AddDays(1), "(unknown)", 8L)],
            rows!.Select(r => (r.Day, r.Model, r.Totals.Input)));
        Assert.Equal(new Totals(2, 3, 30, 300, 3000, 1.5m), rows![1].Totals);
    }

    [Fact]
    public async Task Hourly_groups_by_local_day_and_hour_using_the_time_zone_offset()
    {
        var day = now.Date.AddDays(-2);
        await SaveAsync(
            Message("a", day.AddHours(9).AddMinutes(10), 1),
            Message("b", day.AddHours(9).AddMinutes(50), 2),
            Message("c", day.AddHours(23).AddMinutes(30), 4),
            Message("old", now.AddDays(-40), 8));

        var utc = await client.GetFromJsonAsync<List<HourlyRow>>("/api/usage/hourly?days=30&tzOffsetMinutes=0");
        var plusTwo = await client.GetFromJsonAsync<List<HourlyRow>>("/api/usage/hourly?days=30&tzOffsetMinutes=120");

        Assert.Equal([(day, 9, 3L), (day, 23, 4L)], utc!.Select(r => (r.Day, r.Hour, r.Totals.Input)));
        Assert.Equal(new Totals(2, 3, 30, 300, 3000, 1.5m), utc![0].Totals);
        Assert.Equal([(day, 11, 3L), (day.AddDays(1), 1, 4L)], plusTwo!.Select(r => (r.Day, r.Hour, r.Totals.Input)));
    }

    [Fact]
    public async Task Breakdown_groups_by_model_and_orders_by_total()
    {
        await SaveAsync(
            Message("1", now.AddHours(-2), 1, model: "opus"),
            Message("2", now.AddHours(-1), 5, model: "sonnet"),
            Message("3", now, 2, model: "opus"),
            Message("4", now, 1));

        var rows = await client.GetFromJsonAsync<List<BreakdownRow>>("/api/usage/breakdown?by=model");

        Assert.Equal(["sonnet", "opus", "(unknown)"], rows!.Select(r => r.Key));
        var opus = rows![1];
        Assert.Equal(new Totals(2, 3, 30, 300, 3000, 1.5m), opus.Totals);
        Assert.Equal(now.AddHours(-2), opus.First);
        Assert.Equal(now, opus.Last);
    }

    [Fact]
    public async Task Breakdown_by_model_sends_the_standard_price_of_each_priced_model()
    {
        await SaveAsync(
            Message("1", now, 2, model: "claude-opus-5-5-20260401"),
            Message("2", now, 1, model: "opus"),
            Message("3", now, 3, project: "p2"));

        var byModel = await client.GetFromJsonAsync<List<BreakdownRow>>("/api/usage/breakdown?by=model");
        var byProject = await client.GetFromJsonAsync<List<BreakdownRow>>("/api/usage/breakdown");

        Assert.Equal(["(unknown)", "claude-opus-5-5-20260401", "opus"], byModel!.Select(r => r.Key));
        Assert.Equal([null, (4m, 20m, 5m, 8m, 0.2m), null], byModel!.Select(r => r.Price is { } p
            ? (p.InputPerMTok, p.OutputPerMTok, p.CacheWrite5mPerMTok, p.CacheWrite1hPerMTok, p.CacheReadPerMTok)
            : ((decimal, decimal, decimal, decimal, decimal)?)null));
        Assert.All(byProject!, r => Assert.Null(r.Price));
    }

    [Fact]
    public async Task Breakdown_by_folder_labels_rows_without_one_and_honours_days()
    {
        await SaveAsync(
            Message("1", now, 1, folder: @"C:\a"),
            Message("2", now, 2),
            Message("3", now.AddDays(-10), 9, folder: @"C:\old"));

        var rows = await client.GetFromJsonAsync<List<BreakdownRow>>("/api/usage/breakdown?by=folder&days=7");

        Assert.Equal(["(imported)", @"C:\a"], rows!.Select(r => r.Key));
    }

    [Fact]
    public async Task Breakdown_groups_by_project_by_default()
    {
        await SaveAsync(Message("1", now, 1, project: "p1"), Message("2", now, 2, project: "p2"));

        var rows = await client.GetFromJsonAsync<List<BreakdownRow>>("/api/usage/breakdown");

        Assert.Equal(["p2", "p1"], rows!.Select(r => r.Key));
    }

    [Fact]
    public async Task Every_total_is_the_same_after_old_usage_is_rolled_up()
    {
        await SaveAsync(
            Message("1", now.AddDays(-50).AddMinutes(-7), 1, model: "opus", folder: @"C:"),
            Message("2", now.AddDays(-50).AddMinutes(-3), 2, model: "opus", folder: @"C:"),
            Message("3", now.AddDays(-50), 4, model: "haiku", project: "p2"),
            Message("4", now.AddDays(-45).AddHours(5), 8, model: "opus", folder: @"C:"),
            Message("5", now.AddDays(-2), 16, model: "opus", folder: @"C:"),
            Message("6", now, 32, model: "haiku"));
        string[] urls =
        [
            "/api/usage/summary", "/api/usage/summary?folder=C:%5Ca",
            "/api/usage/daily?days=90&tzOffsetMinutes=0", "/api/usage/daily?days=90&tzOffsetMinutes=480",
            "/api/usage/daily/models?days=90&tzOffsetMinutes=0",
            "/api/usage/hourly?days=90&tzOffsetMinutes=-300",
            "/api/usage/breakdown?by=project", "/api/usage/breakdown?by=model",
            "/api/usage/breakdown?by=session", "/api/usage/breakdown?by=folder&days=90",
        ];
        var before = await LoadAllAsync(urls);

        var retention = new RetentionService(app.Services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Retention:UsageDays"] = "30" }).Build(),
            NullLogger<RetentionService>.Instance);
        var (rolledUp, _) = await retention.PurgeAsync(default);

        Assert.Equal(4, rolledUp);
        Assert.Equal(before, await LoadAllAsync(urls));
    }

    [Fact]
    public async Task Recent_returns_the_newest_rows_first()
    {
        await SaveAsync(Message("old", now.AddHours(-2), 1), Message("new", now, 1), Message("mid", now.AddHours(-1), 1));

        var rows = await client.GetFromJsonAsync<List<UsageMessage>>("/api/usage/recent?take=2");

        Assert.Equal(["new", "mid"], rows!.Select(r => r.MessageKey));
    }

    [Fact]
    public async Task Recent_returns_at_least_one_row()
    {
        await SaveAsync(Message("a", now, 1), Message("b", now.AddHours(-1), 1));

        var rows = await client.GetFromJsonAsync<List<UsageMessage>>("/api/usage/recent?take=0");

        Assert.Single(rows!);
    }

    [Fact]
    public async Task Status_counts_stored_rows_and_tracked_files()
    {
        await SaveAsync(Message("a", now, 1), Message("b", now, 1));
        await using (var db = Db())
        {
            db.TrackedFiles.Add(new TrackedFile { PathHash = "h", Path = @"C:\x.jsonl" });
            await db.SaveChangesAsync();
        }

        var status = await client.GetFromJsonAsync<JsonElement>("/api/status");

        Assert.Equal(2, status.GetProperty("messages").GetInt64());
        Assert.Equal(1, status.GetProperty("trackedFiles").GetInt32());
        Assert.False(status.GetProperty("running").GetBoolean());
    }

    // ── Watch folders ──

    [Fact]
    public async Task Adding_a_folder_saves_its_normalized_path_and_starts_watching_it()
    {
        var path = Path.Combine(root, "a");

        var response = await client.PostAsJsonAsync("/api/folders", new { path = $" \"{path}{Path.DirectorySeparatorChar}\" " });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var folder = await response.Content.ReadFromJsonAsync<WatchFolder>();
        Assert.Equal(path, folder?.Path);
        var status = Assert.Single((await client.GetFromJsonAsync<List<FolderStatus>>("/api/folders"))!);
        Assert.True(status.Watching);
        Assert.True(status.Exists);
        Assert.NotNull(status.LastScanUtc);
    }

    [Fact]
    public async Task Adding_a_folder_twice_is_a_conflict()
    {
        var path = Path.Combine(root, "a");
        await client.PostAsJsonAsync("/api/folders", new { path });

        var response = await client.PostAsJsonAsync("/api/folders", new { path });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("That folder is already in the list.", await ErrorAsync(response));
    }

    [Theory]
    [InlineData("", "Enter a folder path.")]
    [InlineData("   ", "Enter a folder path.")]
    [InlineData("missing", "Folder not found")]
    public async Task Adding_an_invalid_folder_is_a_bad_request(string input, string error)
    {
        var path = input == "missing" ? Path.Combine(root, "missing") : input;

        var response = await client.PostAsJsonAsync("/api/folders", new { path });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.StartsWith(error, await ErrorAsync(response));
    }

    [Fact]
    public async Task Disabling_a_folder_stops_watching_it()
    {
        var id = await AddFolderAsync("a");

        var response = await client.PutAsJsonAsync($"/api/folders/{id}", new { path = "", enabled = false });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var status = Assert.Single((await client.GetFromJsonAsync<List<FolderStatus>>("/api/folders"))!);
        Assert.False(status.Enabled);
        Assert.False(status.Watching);
    }

    [Fact]
    public async Task Moving_a_folder_onto_another_listed_folder_is_a_conflict()
    {
        await AddFolderAsync("a");
        var id = await AddFolderAsync("b");

        var response = await client.PutAsJsonAsync($"/api/folders/{id}", new { path = Path.Combine(root, "a") });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Changing_an_unknown_folder_is_not_found()
    {
        var put = await client.PutAsJsonAsync("/api/folders/999", new { path = "", enabled = false });
        var rescan = await client.PostAsync("/api/folders/999/rescan", null);
        var delete = await client.DeleteAsync("/api/folders/999");

        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, rescan.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [Fact]
    public async Task Deleting_a_folder_removes_it()
    {
        var id = await AddFolderAsync("a");

        var response = await client.DeleteAsync($"/api/folders/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<List<FolderStatus>>("/api/folders"))!);
    }

    [Fact]
    public async Task Rescanning_a_folder_records_the_scan_time()
    {
        var folder = new WatchFolder { Path = Path.Combine(root, "a") };
        await using (var db = Db())
        {
            db.WatchFolders.Add(folder);
            await db.SaveChangesAsync();
        }

        var response = await client.PostAsync($"/api/folders/{folder.Id}/rescan", null);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var status = Assert.Single((await client.GetFromJsonAsync<List<FolderStatus>>("/api/folders"))!);
        Assert.NotNull(status.LastScanUtc);
    }

    /// <summary>Builds one usage row with <paramref name="n"/> input tokens, 10, 100 and 1000 times that for the other counts, and a cost of half that in USD.</summary>
    private static UsageMessage Message(string key, DateTime timestamp, long n,
        string? model = null, string? folder = null, string project = "p") => new()
    {
        MessageKey = key,
        SessionId = "s",
        Project = project,
        Timestamp = timestamp,
        Model = model,
        SourceFolder = folder,
        InputTokens = n,
        OutputTokens = 10 * n,
        CacheCreationTokens = 100 * n,
        CacheReadTokens = 1000 * n,
        CostUsd = 0.5m * n,
    };

    /// <summary>Builds a database context on the shared in-memory connection.</summary>
    private UsageDbContext Db() =>
        new(new DbContextOptionsBuilder<UsageDbContext>().UseSqlite(connection).Options);

    /// <summary>Saves usage rows to the database.</summary>
    private async Task SaveAsync(params UsageMessage[] messages)
    {
        await using var db = Db();
        db.UsageMessages.AddRange(messages);
        await db.SaveChangesAsync();
    }

    /// <summary>Loads the body of each URL in turn.</summary>
    private async Task<List<string>> LoadAllAsync(IEnumerable<string> urls)
    {
        var bodies = new List<string>();
        foreach (var url in urls) bodies.Add(await client.GetStringAsync(url));
        return bodies;
    }

    /// <summary>Saves one subfolder of the temporary root through the API and returns its id.</summary>
    private async Task<int> AddFolderAsync(string name)
    {
        var response = await client.PostAsJsonAsync("/api/folders", new { path = Path.Combine(root, name) });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WatchFolder>())!.Id;
    }

    /// <summary>Loads the error message from a failed API response.</summary>
    private static async Task<string?> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();
}
