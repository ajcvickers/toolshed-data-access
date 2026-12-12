using Dapper;
using Npgsql;
using Toolshed.Infrastructure.Clock;
using Toolshed.Infrastructure.Json;
using Toolshed.Members;

namespace Toolshed.Testing;

/// <summary>OPS-3 test hooks. Mapped only when TEST_HOOKS=1; otherwise every <c>/_test/*</c> request is an unknown route.</summary>
public static class TestHookEndpoints
{
    public static IEndpointRouteBuilder MapTestHooks(this IEndpointRouteBuilder app)
    {
        var hooks = app.MapGroup("/_test");
        hooks.MapPut("/clock", SetClock);
        hooks.MapDelete("/clock", ClearClock);
        hooks.MapPost("/reset", Reset);
        return app;
    }

    private static async Task<IResult> SetClock(HttpContext http, AppClock clock)
    {
        var errors = new ValidationErrors();
        var body = await JsonBody.ReadObjectAsync(http.Request, http.RequestAborted);
        var now = new BodyReader(body, errors).String("now", required: true);
        DateTime parsed = default;
        if (now.HasValue && !DateTime.TryParse(now.Value, null, System.Globalization.DateTimeStyles.AdjustToUniversal
                | System.Globalization.DateTimeStyles.AssumeUniversal, out parsed))
        {
            errors.Add("now", "must be an RFC 3339 timestamp");
        }
        errors.ThrowIfAny();

        await clock.SetAsync(DateTime.SpecifyKind(parsed, DateTimeKind.Utc));
        return Results.NoContent();
    }

    private static async Task<IResult> ClearClock(AppClock clock)
    {
        await clock.ClearAsync();
        return Results.NoContent();
    }

    /// <summary>Deletes all data, idempotency records included, and recreates the built-in admin. The clock is kept.</summary>
    private static async Task<IResult> Reset(HttpContext http, NpgsqlDataSource db, IClock clock, IConfiguration configuration)
    {
        await using var connection = await db.OpenConnectionAsync(http.RequestAborted);
        await using var transaction = await connection.BeginTransactionAsync(http.RequestAborted);

        // Every data table, so tables added by later migrations are covered without listing them here.
        var tables = await connection.QueryAsync<string>("""
            select quote_ident(tablename) from pg_tables
            where schemaname = 'public' and tablename not in ('schema_migrations', 'app_state')
            """, transaction: transaction);
        await connection.ExecuteAsync($"truncate {string.Join(", ", tables)} cascade", transaction: transaction);

        await AdminSeeder.SeedIfEmptyAsync(connection, transaction, AdminSeeder.AdminKeyFrom(configuration), clock.UtcNow);
        await transaction.CommitAsync(http.RequestAborted);
        return Results.NoContent();
    }
}
