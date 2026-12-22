using ClaudeTokenTracker.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>The service that applies pending migrations at host start, retrying until SQL Server accepts the connection.</summary>
public class DatabaseMigrationService(
    IServiceScopeFactory scopes,
    ILogger<DatabaseMigrationService> log) : IHostedService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public Task StartAsync(CancellationToken ct) => RetryUntilSucceededAsync(MigrateAsync, RetryDelay, log, ct);

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Starts the attempt repeatedly until it succeeds, waiting the given delay after each failure.</summary>
    public static async Task RetryUntilSucceededAsync(
        Func<CancellationToken, Task> attempt, TimeSpan delay, ILogger log, CancellationToken ct)
    {
        for (var number = 1; ; number++)
        {
            try
            {
                await attempt(ct);
                if (number > 1) log.LogInformation("Database migration succeeded on attempt {Attempt}", number);
                return;
            }
            catch (Exception ex)
            {
                ct.ThrowIfCancellationRequested();
                if (number == 1)
                    log.LogWarning(ex, "Database migration failed; retrying every {Delay} until it succeeds", delay);
                else
                    log.LogWarning("Database migration attempt {Attempt} failed: {Error}", number, ex.GetBaseException().Message);
            }
            await Task.Delay(delay, ct);
        }
    }

    /// <summary>Updates the database schema to the latest migration in a fresh scope.</summary>
    private async Task MigrateAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<UsageDbContext>().Database.MigrateAsync(ct);
    }
}
