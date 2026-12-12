using Npgsql;
using Toolshed.Api.Features.Reservations;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-8: a tool's blocking intervals within a window of 1 to 90 days.</summary>
public static class ToolAvailability
{
    private const int MaxWindowDays = 90;

    private sealed record BusyInterval(DateOnly From, DateOnly To, string Kind);

    private sealed record AvailabilityResponse(IReadOnlyList<BusyInterval> Busy);

    public static async Task<IResult> HandleAsync(HttpContext http, NpgsqlDataSource db, AppClock clock, string id)
    {
        await using var conn = await db.OpenConnectionAsync();
        if (await ToolQueries.GetAsync(conn, null, id) is null) throw Problems.NotFound();

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var from = query.Date("from");
        var to = query.Date("to");
        if (from is null && !query.Failed("from")) query.Error("from", "Is required.");
        if (to is null && !query.Failed("to")) query.Error("to", "Is required.");
        if (from is not null && to is not null && Dates.DaysBetween(from.Value, to.Value) is < 1 or > MaxWindowDays)
            query.Error("to", $"Must be 1 to {MaxWindowDays} days after from.");
        errors.ThrowIfAny();

        var busy = new List<BusyInterval>();
        await using var reader = await conn.Sql($"""
            SELECT greatest(b.from_date, @from) AS from_date, least(b.to_date, @to) AS to_date, b.kind
            FROM ({BlockingIntervals.Sql}) b
            WHERE b.tool_id = @toolId AND b.from_date < @to AND b.to_date > @from
            ORDER BY 1, 2, CASE b.kind WHEN 'loan' THEN 0 ELSE 1 END
            """, null, ("from", from), ("to", to), ("toolId", id), ("today", clock.Today)).ExecuteReaderAsync();
        while (await reader.ReadAsync())
            busy.Add(new BusyInterval(reader.GetFieldValue<DateOnly>(0), reader.GetFieldValue<DateOnly>(1), reader.GetString(2)));

        return ApiResult.Ok(new AvailabilityResponse(busy));
    }
}
