using Dapper;
using Npgsql;

namespace Toolshed.Infrastructure.Clock;

/// <summary>
/// The real clock, optionally shifted by <c>PUT /_test/clock</c>. The shift is stored as an offset from the real clock,
/// so a set clock keeps advancing in real time, and survives a restart reading as if the server had kept running (OPS-3).
/// </summary>
public sealed class AppClock(NpgsqlDataSource dataSource) : IClock
{
    // Ticks to add to the real clock; 0 when the real clock is in use.
    private long _offsetTicks;

    public DateTime UtcNow => Formats.TruncateToSecond(DateTime.UtcNow.AddTicks(Interlocked.Read(ref _offsetTicks)));

    public DateOnly Today => DateOnly.FromDateTime(UtcNow);

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        var offset = await connection.QuerySingleAsync<long?>("select clock_offset_ticks from app_state where id = 1");
        Interlocked.Exchange(ref _offsetTicks, offset ?? 0);
    }

    public async Task SetAsync(DateTime now)
    {
        // Exact ticks, so the clock reads `now` (not a moment before it) straight after it is set.
        var offset = now.ToUniversalTime().Ticks - DateTime.UtcNow.Ticks;
        await StoreAsync(offset);
        Interlocked.Exchange(ref _offsetTicks, offset);
    }

    public async Task ClearAsync()
    {
        await StoreAsync(null);
        Interlocked.Exchange(ref _offsetTicks, 0);
    }

    private async Task StoreAsync(long? offsetTicks)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await connection.ExecuteAsync("update app_state set clock_offset_ticks = @offsetTicks where id = 1", new { offsetTicks });
    }
}
