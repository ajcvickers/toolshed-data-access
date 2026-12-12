namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Background cleanup, once at startup and then hourly: deletes idempotency records that have expired (IDEM-5), which
/// are no different from absent ones. Page cursors are not purged, because PAGE-1 says they never expire.
/// </summary>
public sealed class Housekeeping(Idempotency idempotency, ILogger<Housekeeping> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            do
            {
                try
                {
                    var purged = await idempotency.PurgeExpiredAsync(stoppingToken);
                    if (purged > 0) logger.LogInformation("Purged {Count} expired idempotency records.", purged);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Housekeeping failed; it will run again in {Interval}.", Interval);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
