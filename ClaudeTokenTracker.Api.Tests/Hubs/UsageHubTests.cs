using System.Threading.Channels;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Hubs;
using ClaudeTokenTracker.Api.Models;
using ClaudeTokenTracker.Api.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClaudeTokenTracker.Api.Tests.Hubs;

/// <summary>Covers <see cref="UsageHub"/> as fed by the running <see cref="TranscriptWatcherService"/>.</summary>
public sealed class UsageHubTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"ctt-{Guid.NewGuid():N}");
    private readonly Channel<int> pushes = Channel.CreateUnbounded<int>();
    private WebApplication app = null!;
    private HubConnection hub = null!;
    private TranscriptWatcherService watcher = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        Directory.CreateDirectory(folder);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<UsageDbContext>(o => o.UseSqlite(connection));
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<TranscriptIngestor>();
        builder.Services.AddSingleton<TranscriptWatcherService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<TranscriptWatcherService>());

        app = builder.Build();
        app.MapHub<UsageHub>("/hubs/usage");
        await using (var db = Db())
        {
            await db.Database.EnsureCreatedAsync();
            db.WatchFolders.Add(new WatchFolder { Path = folder });
            await db.SaveChangesAsync();
        }
        await app.StartAsync();
        watcher = app.Services.GetRequiredService<TranscriptWatcherService>();

        var server = app.GetTestServer();
        hub = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/usage"), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
            })
            .Build();
        hub.On<int>("usageUpdated", n => pushes.Writer.TryWrite(n));
        await hub.StartAsync();
        await WaitUntilAsync(() => watcher.Running);
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await hub.DisposeAsync();
        await app.StopAsync();
        await app.DisposeAsync();
        await connection.DisposeAsync();
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task Sends_the_count_of_new_rows_when_a_watched_transcript_changes()
    {
        File.WriteAllText(Transcript, Assistant("a") + Assistant("b"));

        Assert.Equal(2, await NextPushAsync());
    }

    [Fact]
    public async Task Sends_only_rows_added_since_the_last_push()
    {
        File.WriteAllText(Transcript, Assistant("a"));
        Assert.Equal(1, await NextPushAsync());

        File.AppendAllText(Transcript, Assistant("a") + Assistant("b"));

        Assert.Equal(1, await NextPushAsync());
    }

    [Fact]
    public async Task Sends_nothing_when_a_change_adds_no_usage()
    {
        File.WriteAllText(Transcript, """{"type":"user","message":{"content":"hi"}}""" + "\n");
        await WaitUntilAsync(() => watcher.LastIngestUtc is not null);

        File.AppendAllText(Transcript, Assistant("a"));

        Assert.Equal(1, await NextPushAsync());
    }

    [Fact]
    public async Task Ignores_files_that_are_not_transcripts()
    {
        File.WriteAllText(Path.Combine(folder, "notes.txt"), Assistant("x"));
        File.WriteAllText(Transcript, Assistant("a"));

        Assert.Equal(1, await NextPushAsync());
    }

    private string Transcript => Path.Combine(folder, "session.jsonl");

    /// <summary>Returns one newline-terminated assistant transcript line for a message id.</summary>
    private static string Assistant(string id) =>
        """{"type":"assistant","requestId":"r","message":{"id":""" + $"\"{id}\"" + ""","usage":{"input_tokens":1}}}""" + "\n";

    /// <summary>Builds a database context on the shared in-memory connection.</summary>
    private UsageDbContext Db() =>
        new(new DbContextOptionsBuilder<UsageDbContext>().UseSqlite(connection).Options);

    /// <summary>Loads the next row count the hub pushes to the client.</summary>
    private async Task<int> NextPushAsync()
    {
        using var cts = new CancellationTokenSource(Timeout);
        return await pushes.Reader.ReadAsync(cts.Token);
    }

    /// <summary>Checks a condition every 20 ms until it holds.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var cts = new CancellationTokenSource(Timeout);
        while (!condition()) await Task.Delay(20, cts.Token);
    }
}
