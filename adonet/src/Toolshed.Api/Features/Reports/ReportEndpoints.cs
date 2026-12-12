using Npgsql;
using Toolshed.Api.Features.Loans;
using Toolshed.Api.Features.Tools;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reports;

/// <summary>§11: staff reports.</summary>
public static class ReportEndpoints
{
    private const int MaxWindowDays = 366;

    public static void MapReports(this RouteGroupBuilder api)
    {
        api.MapGet("/reports/utilization", UtilizationAsync);
        api.MapGet("/reports/overdue", OverdueAsync);
    }

    private sealed record UtilizationRow(string Category, long ToolCount, long LoanDays, decimal Utilization, long RevenueCents);

    private sealed record UtilizationReport(IReadOnlyList<UtilizationRow> Rows);

    private sealed record OverdueItem(LoanResponse Loan, long DaysOverdue, long AccruedLateFeeCents);

    private sealed record OverdueReport(IReadOnlyList<OverdueItem> Items);

    /// <summary>REP-1: per current category, over <c>[from, to)</c>.</summary>
    private static async Task<IResult> UtilizationAsync(HttpContext http, NpgsqlDataSource db, AppClock clock)
    {
        Guard.Role(http.Caller(), Role.Staff);

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var from = query.Date("from");
        var to = query.Date("to");
        if (from is null && !query.Failed("from")) query.Error("from", "Is required.");
        if (to is null && !query.Failed("to")) query.Error("to", "Is required.");
        if (from is not null && to is not null && Dates.DaysBetween(from.Value, to.Value) is < 1 or > MaxWindowDays)
            query.Error("to", $"Must be 1 to {MaxWindowDays} days after from.");
        errors.ThrowIfAny();

        var args = new (string, object?)[]
        {
            ("from", from!.Value), ("to", to!.Value), ("today", clock.Today),
            ("start", StartOfDay(from.Value)), ("end", StartOfDay(to.Value)),
        };
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginSnapshotAsync();

        var toolCounts = await PerCategoryAsync(conn, tx, "SELECT category, count(*) FROM tools WHERE NOT retired GROUP BY category", args);

        // A loan occupies [checkout, end): end is the return date, or tomorrow while active, and at least one day.
        var loanDays = await PerCategoryAsync(conn, tx, """
            SELECT t.category,
                   sum(greatest(0, least(@to, span.end_date) - greatest(@from, l.checkout_date)))
            FROM loans l
            JOIN tools t ON t.id = l.tool_id
            CROSS JOIN LATERAL (
                SELECT greatest(CASE WHEN l.status = 'returned' THEN l.returned_date ELSE @today + 1 END,
                                l.checkout_date + 1) AS end_date) span
            WHERE l.checkout_date < @to AND span.end_date > @from
            GROUP BY t.category
            """, args);

        // Charges and waivers, each by its own postedAt. A waiver copies the links of the charge it waives, so its
        // tool is that charge's tool: the loan's tool, or the reservation's when there is no loan.
        var revenue = await PerCategoryAsync(conn, tx, """
            SELECT t.category, sum(e.amount_cents)
            FROM ledger_entries e
            LEFT JOIN loans l ON l.id = e.loan_id
            LEFT JOIN reservations r ON r.id = e.reservation_id
            JOIN tools t ON t.id = coalesce(l.tool_id, r.tool_id)
            WHERE e.type IN ('rental-fee', 'late-fee', 'no-show-fee', 'waiver')
              AND e.posted_at >= @start AND e.posted_at < @end
            GROUP BY t.category
            """, args);

        var days = Dates.DaysBetween(from.Value, to.Value);
        var rows = Categories.All.Select(category =>
        {
            var count = toolCounts.GetValueOrDefault(category);
            var occupied = loanDays.GetValueOrDefault(category);
            return new UtilizationRow(category, count, occupied, Utilization.Ratio(occupied, count, days),
                revenue.GetValueOrDefault(category));
        }).ToList();
        return ApiResult.Ok(new UtilizationReport(rows));
    }

    /// <summary>REP-2: active loans past their due date, most overdue first.</summary>
    private static async Task<IResult> OverdueAsync(HttpContext http, NpgsqlDataSource db, AppClock clock)
    {
        Guard.Role(http.Caller(), Role.Staff);

        var today = clock.Today;
        var items = new List<OverdueItem>();
        await using var conn = await db.OpenConnectionAsync();
        await using var reader = await conn.Sql($"""
            SELECT {LoanQueries.Columns} FROM {LoanQueries.From}
            WHERE l.status = 'active' AND l.due_date < @today
            ORDER BY l.due_date, l.id
            """, null, ("today", today)).ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var loan = LoanQueries.Read(reader);
            items.Add(new OverdueItem(loan, Dates.DaysBetween(loan.DueDate, today),
                Fees.Late(loan.DailyFeeCents, loan.DueDate, today)));
        }

        return ApiResult.Ok(new OverdueReport(items));
    }

    private static async Task<Dictionary<string, long>> PerCategoryAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string sql, (string, object?)[] args)
    {
        var result = new Dictionary<string, long>();
        await using var reader = await conn.Sql(sql, tx, args).ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result[reader.GetString(0)] = Convert.ToInt64(reader.GetValue(1));
        return result;
    }

    private static DateTimeOffset StartOfDay(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
