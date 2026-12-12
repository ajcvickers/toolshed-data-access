using Npgsql;
using Toolshed.Api.Features.Members;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Startup work that must finish before the server accepts requests (OPS-1, OPS-2): wait for the database,
/// migrate, load the persisted test clock and seed the built-in admin. Hosted services start before the
/// HTTP server, so /health only answers once this is done.
/// </summary>
public sealed class Startup(
    NpgsqlDataSource dataSource, AppClock clock, ToolshedSettings settings, ILogger<Startup> logger) : IHostedService
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await WaitForDatabaseAsync(cancellationToken);
        await Migrator.RunAsync(dataSource, cancellationToken);
        await clock.LoadAsync(cancellationToken);

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken);
        await AdminSeeder.EnsureAdminAsync(conn, tx, settings.AdminApiKey, clock.Now);
        await tx.CommitAsync(cancellationToken);
        logger.LogInformation("Database ready: migrations applied, clock loaded, admin seeded.");
        if (settings.TestHooksEnabled)
            logger.LogWarning("Test hooks are enabled (TEST_HOOKS=1): anyone can reset all data and move the clock. "
                + "Never enable them outside testing.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task WaitForDatabaseAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + ConnectTimeout;
        while (true)
        {
            try
            {
                await using var conn = await dataSource.OpenConnectionAsync(ct);
                return;
            }
            catch (NpgsqlException ex) when (DateTime.UtcNow < deadline)
            {
                logger.LogWarning("Database not reachable yet ({Message}); retrying.", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
    }
}
