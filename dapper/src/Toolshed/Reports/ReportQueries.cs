using Dapper;
using Npgsql;
using Toolshed.Loans;

namespace Toolshed.Reports;

/// <summary>The SQL behind §11. Each utilization query returns one value per category that has any.</summary>
public static class ReportQueries
{
    /// <summary>REP-1 <c>toolCount</c>: tools that are not retired, by current category.</summary>
    public static Task<Dictionary<string, long>> ToolCountsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction) =>
        ByCategoryAsync(connection, transaction, new { }, """
            select category, count(*) from tools where not retired group by category
            """);

    /// <summary>
    /// REP-1 <c>loanDays</c>: days of <c>[from, to)</c> covered by loans, by the tool's current category. A loan occupies
    /// <c>[checkout, end)</c>: end is the return date, or today + 1 while active, and at least checkout + 1. Only loans
    /// that can overlap the range are read.
    /// </summary>
    public static Task<Dictionary<string, long>> LoanDaysAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DateOnly from, DateOnly to, DateOnly today) =>
        ByCategoryAsync(connection, transaction, new { from, to, today }, """
            select t.category, sum(least(@to::date, l.end_date) - greatest(@from::date, l.checkout_date))
            from (
                select tool_id, checkout_date,
                       greatest(coalesce(returned_date, @today::date + 1), checkout_date + 1) as end_date
                from loans
                where checkout_date < @to::date
            ) l
            join tools t on t.id = l.tool_id
            where l.end_date > @from::date
            group by t.category
            """);

    /// <summary>
    /// REP-1 <c>revenueCents</c>: charges, and waivers of charges, posted in <c>[from 00:00Z, to 00:00Z)</c>, by the
    /// current category of the entry's tool. A waiver carries the links of the entry it waives, so both resolve to the same
    /// tool; payments have no links and never count.
    /// </summary>
    public static Task<Dictionary<string, long>> RevenueAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DateOnly from, DateOnly to) =>
        ByCategoryAsync(connection, transaction, new { from, to }, """
            select t.category, sum(e.amount_cents)
            from ledger_entries e
            left join loans l on l.id = e.loan_id
            left join reservations r on r.id = e.reservation_id
            join tools t on t.id = coalesce(l.tool_id, r.tool_id)
            where e.posted_at >= (@from::date)::timestamp at time zone 'UTC'
              and e.posted_at < (@to::date)::timestamp at time zone 'UTC'
              and e.type <> 'payment'
            group by t.category
            """);

    /// <summary>REP-2: active loans past their due date, most overdue first, then by id.</summary>
    public static Task<IEnumerable<LoanRow>> OverdueLoansAsync(NpgsqlConnection connection, DateOnly today) =>
        connection.QueryAsync<LoanRow>($"""
            {LoanQueries.SelectLoan}
            where l.status = 'active' and l.due_date < @today
            order by l.due_date, l.id
            """, new { today });

    private static async Task<Dictionary<string, long>> ByCategoryAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, object parameters, string sql) =>
        (await connection.QueryAsync<(string Category, long Value)>(sql, parameters, transaction))
            .ToDictionary(row => row.Category, row => row.Value);
}
