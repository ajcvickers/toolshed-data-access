using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

/// <summary>LOAN-5: GET /loans/{id} (the owner or staff).</summary>
public static class GetLoan
{
    public static async Task<Reply> Handle(RequestContext ctx, ToolshedDb db) =>
        Reply.Ok(await LoanQueries.ToDtoAsync(db, ctx.Resource<Loan>()));
}
