using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

/// <summary>LOAN-4: POST /loans/{id}/return (staff).</summary>
public static class ReturnLoan
{
    public static async Task<Reply> Handle(string id, HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var body = await JsonBody.ReadAsync(http);
        if (!body.IsObject) return Problems.InvalidBody();

        var errors = new Errors();
        var condition = body.Enum<ToolCondition>("condition", errors);
        errors.RequireIfMissing("condition", condition);
        if (errors.Any) return Problems.Validation(errors);

        await using var transaction = await db.BeginWorkAsync();
        // Lock order: tool, then loan.
        var tool = (await db.LockToolAsync(ctx.Resource<Loan>().ToolId))!;
        var loan = (await db.LockLoanAsync(id))!;
        if (loan.Status != LoanStatus.Active) return Problems.Of(ProblemType.InvalidState);

        var today = ctx.Today;
        loan.ReturnedDate = today;
        loan.ReturnCondition = condition.Value;
        loan.Status = LoanStatus.Returned;
        loan.DepositStatus = condition.Value == ToolCondition.Broken ? DepositStatus.Forfeited : DepositStatus.Released;
        tool.Condition = condition.Value;
        var lateFee = LedgerPosting.Charge(LedgerType.LateFee, Fees.Late(loan.DailyFeeCents, loan.DueDate, today),
            loan.MemberId, ctx.Now, loan.Id, loan.ReservationId, loan.ToolId);
        if (lateFee is not null) db.LedgerEntries.Add(lateFee);

        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Reply.Ok(await LoanQueries.ToDtoAsync(db, loan));
    }
}
