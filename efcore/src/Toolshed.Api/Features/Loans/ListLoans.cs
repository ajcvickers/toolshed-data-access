using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

/// <summary>LOAN-6: GET /loans (any role), paginated, sorted by checkoutDate descending then id ascending.</summary>
public static class ListLoans
{
    private const string Endpoint = "loans";
    private static readonly KeysetOrder<Loan> Order = KeysetOrder<Loan>.By(l => l.CheckoutDate, KeyCodecs.Date, descending: true);

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db, CursorCodec cursors)
    {
        var errors = new Errors();
        var query = new QueryReader(http.Request.Query, errors);
        var memberId = query.Single("memberId");
        var toolId = query.Single("toolId");
        var statuses = query.EnumSet<LoanStatus>("status");
        var overdue = query.Boolean("overdue");
        var page = PageRequest.Read(query);
        if (errors.Any) return Problems.Validation(errors);

        var overdueOnly = overdue is { Ok: true, Value: true }; // overdue=false is the same as absent
        var filterKey = new FilterKey()
            .Add("memberId", memberId.Ok ? memberId.Value : null)
            .Add("toolId", toolId.Ok ? toolId.Value : null)
            .AddSet("status", statuses.Select(WireEnum.Name))
            .Add("overdue", overdueOnly ? "true" : null)
            .ToString();

        var loans = db.Loans.AsNoTracking();
        if (!ctx.Caller.IsStaff)
        {
            var callerId = ctx.Caller.Id;
            loans = loans.Where(l => l.MemberId == callerId);
        }
        if (memberId.Ok) loans = loans.Where(l => l.MemberId == memberId.Value);
        if (toolId.Ok) loans = loans.Where(l => l.ToolId == toolId.Value);
        if (statuses.Count > 0) loans = loans.Where(l => statuses.Contains(l.Status));
        if (overdueOnly)
        {
            var today = ctx.Today;
            loans = loans.Where(l => l.Status == LoanStatus.Active && l.DueDate < today);
        }

        var pager = new Pager<Loan>(cursors, Endpoint, filterKey, page, Order);
        if (pager.Query(loans) is not { } pageQuery) return Problems.Of(ProblemType.InvalidCursor);
        var rows = await pageQuery.ToListAsync();
        var next = pager.NextCursor(rows);
        return Reply.Ok(new Page<LoanDto>(await LoanQueries.ToDtosAsync(db, rows), next));
    }
}
