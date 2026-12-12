using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Features.Ledger;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reports;

/// <summary>REP-1: GET /reports/utilization?from=&amp;to= (staff). Tools are grouped by their current category.</summary>
public static class UtilizationReport
{
    public const int MaxRangeDays = 366;

    public sealed record Row(string Category, int ToolCount, long LoanDays, decimal Utilization, long RevenueCents);

    public sealed record Report(IReadOnlyList<Row> Rows);

    private sealed record CategoryCount(string Category, int Value);

    private sealed record CategorySum(string Category, long Value);

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db)
    {

        var errors = new Errors();
        var query = new QueryReader(http.Request.Query, errors);
        var fromInput = query.Date("from");
        errors.RequireIfMissing("from", fromInput);
        var toInput = query.Date("to");
        errors.RequireIfMissing("to", toInput);
        if (fromInput.Ok && toInput.Ok && Dates.DaysBetween(fromInput.Value, toInput.Value) is < 1 or > MaxRangeDays)
            errors.Add("to", "must be 1 to 366 days after from.");
        if (errors.Any) return Problems.Validation(errors);

        var (from, to) = (fromInput.Value, toInput.Value);
        var tomorrow = ctx.Today.AddDays(1);
        var fromTs = Dates.StartOfDay(from);
        var toTs = Dates.StartOfDay(to);

        // toolCount: tools not retired at the time of the request.
        var toolCounts = await db.Database.SqlQuery<CategoryCount>($"""
            SELECT category AS "Category", count(*)::int AS "Value"
            FROM tools WHERE NOT retired GROUP BY category
            """).ToDictionaryAsync(c => c.Category, c => c.Value);

        // loanDays: |[from, to) ∩ [checkoutDate, end)|, end = returnedDate (returned) or today + 1 (active),
        // but never earlier than checkoutDate + 1. Loans of retired tools count too.
        var loanDays = await db.Database.SqlQuery<CategorySum>($"""
            SELECT t.category AS "Category",
                   sum(GREATEST(0, LEAST({to}, GREATEST(COALESCE(l.returned_date, {tomorrow}), l.checkout_date + 1))
                                   - GREATEST({from}, l.checkout_date)))::bigint AS "Value"
            FROM loans l JOIN tools t ON t.id = l.tool_id
            GROUP BY t.category
            """).ToDictionaryAsync(c => c.Category, c => c.Value);

        // revenueCents: charges and their waivers, by the entry's tool, each posted in [from, to).
        var revenue = await db.Database.SqlQuery<CategorySum>($"""
            SELECT t.category AS "Category", sum(e.amount_cents)::bigint AS "Value"
            FROM ledger_entries e JOIN tools t ON t.id = e.tool_id
            WHERE e.type IN ('rental-fee', 'late-fee', 'no-show-fee', 'waiver')
              AND e.posted_at >= {fromTs} AND e.posted_at < {toTs}
            GROUP BY t.category
            """).ToDictionaryAsync(c => c.Category, c => c.Value);

        var days = Dates.DaysBetween(from, to);
        var rows = WireEnum.Names<ToolCategory>()
            .Order(StringComparer.Ordinal)
            .Select(category =>
            {
                var toolCount = toolCounts.GetValueOrDefault(category);
                var loanDayCount = loanDays.GetValueOrDefault(category);
                return new Row(category, toolCount, loanDayCount,
                    Rounding.Ratio4(loanDayCount, (long)toolCount * days), revenue.GetValueOrDefault(category));
            })
            .ToList();
        return Reply.Ok(new Report(rows));
    }
}
