using ClaudeTokenTracker.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClaudeTokenTracker.Api.Tests.Services;

/// <summary>Covers <see cref="DatabaseMigrationService"/>.</summary>
public class DatabaseMigrationServiceTests
{
    /// <summary>Starts the retry loop over an attempt that fails the given number of times and returns the attempt count.</summary>
    private static async Task<int> RunAsync(int failures)
    {
        var attempts = 0;
        await DatabaseMigrationService.RetryUntilSucceededAsync(
            _ => ++attempts <= failures
                ? Task.FromException(new InvalidOperationException("SQL Server unreachable"))
                : Task.CompletedTask,
            TimeSpan.Zero, NullLogger.Instance, CancellationToken.None);
        return attempts;
    }

    [Fact]
    public async Task Reachable_database_migrates_on_the_first_attempt()
    {
        Assert.Equal(1, await RunAsync(failures: 0));
    }

    [Fact]
    public async Task Unreachable_database_is_retried_until_an_attempt_succeeds()
    {
        Assert.Equal(21, await RunAsync(failures: 20));
    }

    [Fact]
    public async Task Stopping_during_the_wait_ends_the_loop()
    {
        using var cts = new CancellationTokenSource();
        var attempts = 0;

        var run = DatabaseMigrationService.RetryUntilSucceededAsync(
            _ =>
            {
                attempts++;
                throw new InvalidOperationException("SQL Server unreachable");
            },
            TimeSpan.FromHours(1), NullLogger.Instance, cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Stopping_during_an_attempt_ends_as_cancellation_whatever_the_attempt_threw()
    {
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DatabaseMigrationService.RetryUntilSucceededAsync(
                _ =>
                {
                    cts.Cancel();
                    throw new InvalidOperationException("Connection attempt failed");
                },
                TimeSpan.FromHours(1), NullLogger.Instance, cts.Token));
    }
}
