using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;

namespace Toolshed.Api.Infrastructure;

public interface IClock
{
    /// <summary>The server clock (OPS-3), truncated to whole seconds (GEN-4).</summary>
    DateTimeOffset UtcNow { get; }
}

/// <summary>
/// Real time plus a test offset. The offset is persisted, so after a restart the clock reads as if the
/// server had kept running (OPS-3).
/// </summary>
public sealed class ClockService(IServiceScopeFactory scopes, TimeProvider time) : IClock
{
    private long _offsetTicks;

    public DateTimeOffset UtcNow
    {
        get
        {
            return Read(time.GetUtcNow(), Interlocked.Read(ref _offsetTicks));
        }
    }

    /// <summary>The offset that makes the clock read `target` when real time is `real`.</summary>
    public static long OffsetFor(DateTimeOffset target, DateTimeOffset real) => (target - real).Ticks;

    /// <summary>The clock reading for a real time and offset, truncated to whole seconds.</summary>
    public static DateTimeOffset Read(DateTimeOffset real, long offset)
    {
        var now = real.AddTicks(offset);
        return new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    public async Task LoadAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ToolshedDb>();
        var state = await db.ClockState.AsNoTracking().SingleOrDefaultAsync();
        Interlocked.Exchange(ref _offsetTicks, state?.OffsetTicks ?? 0);
    }

    public async Task SetAsync(DateTimeOffset now)
    {
        var offset = OffsetFor(now, time.GetUtcNow());
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ToolshedDb>();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO clock_state (id, offset_ticks) VALUES (1, {offset}) ON CONFLICT (id) DO UPDATE SET offset_ticks = EXCLUDED.offset_ticks");
        Interlocked.Exchange(ref _offsetTicks, offset);
    }

    public async Task ClearAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ToolshedDb>();
        await db.ClockState.ExecuteDeleteAsync();
        Interlocked.Exchange(ref _offsetTicks, 0);
    }
}
