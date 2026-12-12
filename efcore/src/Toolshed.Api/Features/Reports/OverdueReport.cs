using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Features.Loans;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reports;

/// <summary>REP-2: GET /reports/overdue (staff). Not paginated.</summary>
public static class OverdueReport
{
    public sealed record Item(LoanDto Loan, int DaysOverdue, long AccruedLateFeeCents);

    public sealed record Report(IReadOnlyList<Item> Items);

    public static async Task<Reply> Handle(RequestContext ctx, ToolshedDb db)
    {

        var today = ctx.Today;
        // Sorted by daysOverdue descending (= dueDate ascending), then loan id ascending.
        var loans = await db.Loans.AsNoTracking()
            .Where(l => l.Status == LoanStatus.Active && l.DueDate < today)
            .OrderBy(l => l.DueDate).ThenBy(l => l.Id)
            .ToListAsync();
        var dtos = await LoanQueries.ToDtosAsync(db, loans);
        var items = loans.Zip(dtos, (loan, dto) => new Item(
            dto, Dates.DaysBetween(loan.DueDate, today), Fees.Late(loan.DailyFeeCents, loan.DueDate, today))).ToList();
        return Reply.Ok(new Report(items));
    }
}
