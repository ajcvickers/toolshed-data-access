using Npgsql;

namespace Toolshed.Infrastructure.Database;

/// <summary>
/// Startup work against a database that may still be starting: transient failures are retried with a fixed delay until a
/// time limit, then the last error is thrown and the server exits.
/// </summary>
public static class StartupRetry
{
    /// <summary>Connection failures that a database still coming up produces.</summary>
    public static bool IsTransient(Exception exception) =>
        exception is NpgsqlException { IsTransient: true } or TimeoutException
        || (exception is PostgresException { SqlState: PostgresErrorCodes.CannotConnectNow });

    public static async Task RunAsync(
        Func<CancellationToken, Task> action, TimeSpan limit, TimeSpan delay, Func<Exception, bool> isTransient, ILogger logger,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + limit;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action(cancellationToken);
                return;
            }
            catch (Exception e) when (isTransient(e) && DateTime.UtcNow + delay < deadline)
            {
                logger.LogWarning("The database is not reachable yet (attempt {Attempt}): {Error}", attempt, e.Message);
                await Task.Delay(delay, cancellationToken);
            }
        }
    }
}
