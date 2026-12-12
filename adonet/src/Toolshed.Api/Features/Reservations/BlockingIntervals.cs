using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

/// <summary>
/// RES-6: the date ranges during which a tool cannot be booked. Each <c>reserved</c> reservation blocks
/// <c>[start_date, end_date)</c>; each active loan blocks <c>[checkout_date, max(due_date, today + 1))</c>, so an
/// overdue loan keeps blocking until it is returned.
/// </summary>
public static class BlockingIntervals
{
    /// <summary>Columns <c>tool_id, from_date, to_date, kind</c>; needs the <c>@today</c> parameter.</summary>
    public const string Sql = """
        SELECT r.tool_id, r.start_date AS from_date, r.end_date AS to_date, 'reservation' AS kind
        FROM reservations r
        WHERE r.status = 'reserved'
        UNION ALL
        SELECT l.tool_id, l.checkout_date AS from_date, greatest(l.due_date, @today::date + 1) AS to_date, 'loan' AS kind
        FROM loans l
        WHERE l.status = 'active'
        """;

    /// <summary>Whether any blocking interval of the tool overlaps the half-open range <c>[from, to)</c> (RES-5).</summary>
    public static async Task<bool> OverlapExistsAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string toolId, DateOnly from, DateOnly to, DateOnly today) =>
        await conn.ScalarAsync<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM ({Sql}) b
                WHERE b.tool_id = @toolId AND b.from_date < @to AND b.to_date > @from)
            """, tx, ("toolId", toolId), ("from", from), ("to", to), ("today", today));
}
