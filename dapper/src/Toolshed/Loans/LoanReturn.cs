using Npgsql;
using Toolshed.Infrastructure.Errors;
using Toolshed.Ledger;
using Toolshed.Tools;

namespace Toolshed.Loans;

/// <summary>LOAN-4: returning a loan.</summary>
public static class LoanReturn
{
    /// <summary>
    /// Returns <paramref name="loan"/> in <paramref name="condition"/>. The caller holds the loan's row lock; this locks its
    /// tool next, so of concurrent returns one wins and the rest get 409 <c>invalid-state</c>. Sets the tool's condition,
    /// releases the deposit (forfeits it for <c>broken</c>) and posts a late fee of <c>2 × dailyFeeCents</c> per day past
    /// the due date. Returns the loan as read inside the transaction.
    /// </summary>
    public static async Task<LoanRow> ReturnAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LoanRow loan, string condition, DateOnly today,
        DateTime now)
    {
        await ToolQueries.FindForUpdateAsync(connection, loan.ToolId, transaction);
        if (loan.Status != "active")
        {
            throw Problem.InvalidState();
        }

        var depositStatus = condition == "broken" ? "forfeited" : "released";
        await LoanQueries.MarkReturnedAsync(connection, transaction, loan.Id, today, condition, depositStatus);
        await ToolQueries.SetConditionAsync(connection, transaction, loan.ToolId, condition);
        await LedgerPostings.PostChargeAsync(connection, transaction, loan.MemberId, "late-fee",
            LateFeeCents(loan, today), now, loan.Id, loan.ReservationId);
        return (await LoanQueries.FindAsync(connection, loan.Id, transaction))!;
    }

    /// <summary>
    /// The late fee for returning <paramref name="loan"/> on <paramref name="returnedOn"/>: <c>2 × dailyFeeCents</c> (the
    /// loan's fee, FEE-1) per day past the due date, or 0. REP-2's accrued fee is this, for a return today.
    /// </summary>
    public static long LateFeeCents(LoanRow loan, DateOnly returnedOn) =>
        2 * loan.DailyFeeCents * Math.Max(0, returnedOn.DayNumber - loan.DueDate.DayNumber);
}
