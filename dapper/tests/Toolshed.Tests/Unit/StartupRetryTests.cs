using Microsoft.Extensions.Logging.Abstractions;
using Toolshed.Infrastructure.Database;

namespace Toolshed.Tests.Unit;

/// <summary>Startup waits for a database that is still coming up, for a bounded time.</summary>
public class StartupRetryTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(10);

    [Fact]
    public async Task Transient_failures_are_retried_until_the_action_succeeds()
    {
        var attempts = 0;

        await StartupRetry.RunAsync(_ =>
        {
            if (++attempts < 3) throw new TimeoutException("not up yet");
            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(5), Delay, _ => true, NullLogger.Instance, CancellationToken.None);

        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task It_gives_up_after_the_time_limit_with_the_last_error()
    {
        var error = await Assert.ThrowsAsync<TimeoutException>(() => StartupRetry.RunAsync(
            _ => throw new TimeoutException("never up"), TimeSpan.FromMilliseconds(100), Delay, _ => true,
            NullLogger.Instance, CancellationToken.None));

        Assert.Equal("never up", error.Message);
    }

    [Fact]
    public async Task Other_failures_are_not_retried()
    {
        var attempts = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => StartupRetry.RunAsync(_ =>
        {
            attempts++;
            throw new InvalidOperationException("bad config");
        }, TimeSpan.FromSeconds(5), Delay, e => e is TimeoutException, NullLogger.Instance, CancellationToken.None));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Connection_failures_and_timeouts_are_transient_configuration_errors_are_not()
    {
        Assert.True(StartupRetry.IsTransient(new TimeoutException()));
        Assert.True(StartupRetry.IsTransient(new Npgsql.NpgsqlException("refused", new System.Net.Sockets.SocketException(111))));
        Assert.False(StartupRetry.IsTransient(new Npgsql.NpgsqlException("bad password")));
        Assert.False(StartupRetry.IsTransient(new InvalidOperationException("DATABASE_URL is not set.")));
        Assert.True(StartupRetry.IsTransient(new Npgsql.PostgresException("the database system is starting up", "FATAL", "FATAL", "57P03")));
        Assert.False(StartupRetry.IsTransient(new Npgsql.PostgresException("password authentication failed", "FATAL", "FATAL", "28P01")));
    }
}
