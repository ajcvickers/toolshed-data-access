using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.TestHooks;

/// <summary>Something holding in-memory state that a reset must clear.</summary>
public interface IResetListener
{
    void OnReset();
}

/// <summary>OPS-3 test hooks. Mapped only when TEST_HOOKS=1; otherwise the fallback answers 404.</summary>
public static class TestHookEndpoints
{
    public static void MapTestHooks(this IEndpointRouteBuilder app)
    {
        app.MapPut("/_test/clock", SetClock);
        app.MapDelete("/_test/clock", async (ClockService clock) =>
        {
            await clock.ClearAsync();
            return Reply.NoContent();
        });
        app.MapPost("/_test/reset", Reset);
    }

    private static async Task<Reply> SetClock(HttpContext http, ClockService clock)
    {
        var errors = new Errors();
        var now = (await JsonBody.ReadAsync(http)).String("now", errors);
        if (!now.Ok || !DateTimeOffset.TryParse(now.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value))
        {
            errors.Add("now", "must be an RFC 3339 timestamp.");
            return Problems.Validation(errors);
        }
        await clock.SetAsync(value);
        return Reply.NoContent();
    }

    private static async Task<Reply> Reset(ToolshedDb db, IClock clock, IConfiguration config,
        IEnumerable<IResetListener> listeners)
    {
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE members, tools, reservations, loans, ledger_entries, idempotency_records");
        await Bootstrap.EnsureAdminAsync(db, config["ADMIN_API_KEY"], clock.UtcNow);
        foreach (var listener in listeners) listener.OnReset();
        return Reply.NoContent();
    }
}
