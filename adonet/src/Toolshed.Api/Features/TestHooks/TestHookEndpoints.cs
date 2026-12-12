using Npgsql;
using Toolshed.Api.Features.Members;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.TestHooks;

/// <summary>OPS-3 test hooks. No authentication; 404 unless TEST_HOOKS is 1.</summary>
public static class TestHookEndpoints
{
    public static void MapTestHooks(this IEndpointRouteBuilder app)
    {
        var hooks = app.MapGroup("/_test").AddEndpointFilter(async (context, next) =>
        {
            var settings = context.HttpContext.RequestServices.GetRequiredService<ToolshedSettings>();
            if (!settings.TestHooksEnabled) throw Problems.NotFound();
            return await next(context);
        });

        hooks.MapPut("/clock", SetClockAsync);
        hooks.MapDelete("/clock", ClearClockAsync);
        hooks.MapPost("/reset", ResetAsync);
    }

    private static async Task<IResult> SetClockAsync(HttpRequest request, AppClock clock)
    {
        var body = await RequestBody.ReadAsync(request);
        var errors = new ValidationErrors();
        var text = body.Reader(errors).RequiredString("now");
        if (text is null || !DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal, out var now))
        {
            errors.Add("now", "Must be an RFC 3339 timestamp.");
            throw Problems.Validation(errors);
        }

        await clock.SetAsync(now);
        return ApiResult.NoContent();
    }

    private static async Task<IResult> ClearClockAsync(AppClock clock)
    {
        await clock.ClearAsync();
        return ApiResult.NoContent();
    }

    /// <summary>Deletes all data, idempotency records and cursors; keeps schema and clock; re-seeds the admin.</summary>
    private static async Task<IResult> ResetAsync(
        NpgsqlDataSource dataSource, AppClock clock, ToolshedSettings settings, ExpirySweeper sweeper)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecAsync("""
            TRUNCATE members, tools, reservations, loans, ledger_entries, idempotency_records, page_cursors
            """, tx);
        await AdminSeeder.EnsureAdminAsync(conn, tx, settings.AdminApiKey, clock.Now);
        await tx.CommitAsync();
        sweeper.Invalidate();
        return ApiResult.NoContent();
    }
}
