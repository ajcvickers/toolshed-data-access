namespace Toolshed.Api.Infrastructure;

/// <summary>Source-generated log messages (no boxing or parsing of the template per call).</summary>
public static partial class ServerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Unhandled exception for {Method} {Path}")]
    public static partial void UnhandledException(this ILogger logger, Exception? exception, string method, string path);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning,
        Message = "Could not release the claim on Idempotency-Key {Key}; the next request with it will take it over")]
    public static partial void IdempotencyClaimNotReleased(this ILogger logger, Exception exception, string key);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning,
        Message = "TEST_HOOKS=1: /_test/* can reset all data and move the clock without authentication. Never enable it in production.")]
    public static partial void TestHooksEnabled(this ILogger logger);
}
