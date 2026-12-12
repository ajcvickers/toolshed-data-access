using Npgsql;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// The server clock (OPS-3). Every rule that uses "now" or "today" reads it. When a test sets it, it keeps
/// advancing in real time from the value set; the setting is persisted so that it survives a restart.
/// </summary>
public sealed class AppClock(NpgsqlDataSource dataSource, TimeProvider real)
{
    private sealed record Offset(DateTimeOffset Value, DateTimeOffset SetAtReal);

    private volatile Offset? _offset;

    /// <summary>Raised after the clock is set or cleared.</summary>
    public event Action? Changed;

    /// <summary>The current time, truncated to the whole second (GEN-4).</summary>
    public DateTimeOffset Now
    {
        get
        {
            var realNow = real.GetUtcNow();
            var offset = _offset;
            var now = offset is null ? realNow : offset.Value + (realNow - offset.SetAtReal);
            return new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        }
    }

    /// <summary>The current UTC calendar date.</summary>
    public DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);

    public async Task SetAsync(DateTimeOffset value)
    {
        var offset = new Offset(value.ToUniversalTime(), real.GetUtcNow());
        await SaveAsync(offset);
    }

    public Task ClearAsync() => SaveAsync(null);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var reader = await conn.Sql("SELECT clock_value, clock_set_at_real FROM app_state WHERE id = 1")
            .ExecuteReaderAsync(ct);
        _offset = await reader.ReadAsync(ct) && !reader.IsDBNull(0)
            ? new Offset(reader.GetFieldValue<DateTimeOffset>(0), reader.GetFieldValue<DateTimeOffset>(1))
            : null;
    }

    private async Task SaveAsync(Offset? offset)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        await conn.ExecAsync(
            "UPDATE app_state SET clock_value = @value, clock_set_at_real = @setAt WHERE id = 1",
            null, ("value", offset?.Value), ("setAt", offset?.SetAtReal));
        _offset = offset;
        Changed?.Invoke();
    }
}
