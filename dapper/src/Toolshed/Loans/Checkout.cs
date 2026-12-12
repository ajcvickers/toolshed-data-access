using Npgsql;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Errors;
using Toolshed.Ledger;
using Toolshed.Members;
using Toolshed.Reservations;
using Toolshed.Tools;

namespace Toolshed.Loans;

/// <summary>
/// LOAN-1, LOAN-2: the two forms of checking out a tool. Each creates the active loan, posts its rental fee and returns
/// the loan as read inside the transaction, so the response is what commits. The caller has begun the request's
/// transaction and taken the first lock of the form.
/// </summary>
public static class Checkout
{
    /// <summary>
    /// The reservation form. The caller holds <paramref name="reservation"/>'s row lock; this locks its tool next. Rules,
    /// in order: the reservation is <c>reserved</c> and starts today (<c>invalid-state</c>), then the tool is not broken and
    /// not on loan (<c>tool-unavailable</c>). Suspension, balance and the active-item limit are not re-checked. The loan is
    /// due on the reservation's end date at the reservation's fee (FEE-1), and the reservation becomes <c>checked-out</c>.
    /// </summary>
    public static async Task<LoanRow> FromReservationAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, ReservationRow reservation, DateOnly today, DateTime now)
    {
        var tool = (await ToolQueries.FindForUpdateAsync(connection, reservation.ToolId, transaction))!;
        if (reservation.Status != "reserved" || today != reservation.StartDate)
        {
            throw Problem.InvalidState();
        }
        if (tool.Condition == "broken" || await LoanQueries.ToolHasActiveLoanAsync(connection, tool.Id, transaction))
        {
            throw Problem.ToolUnavailable();
        }

        var loanId = Ids.New();
        await LoanQueries.InsertAsync(connection, transaction, loanId, tool.Id, reservation.MemberId, reservation.Id,
            today, reservation.EndDate, reservation.DailyFeeCents, tool.DepositCents);
        await ReservationQueries.MarkCheckedOutAsync(connection, transaction, reservation.Id, loanId);
        await PostRentalFeeAsync(connection, transaction, reservation.MemberId, loanId, reservation.Id,
            reservation.DailyFeeCents, today, reservation.EndDate, now);
        return (await LoanQueries.FindAsync(connection, loanId, transaction))!;
    }

    /// <summary>
    /// The walk-in form, booked as a reservation for <c>[today, dueDate)</c> under the RES-3 rules, where rule 1 also
    /// refuses a tool that is on loan. The caller holds the <see cref="Booking.LockAsync"/> locks (member, then tool), so
    /// RES-4 holds. The loan takes the tool's current fee (FEE-1).
    /// </summary>
    public static async Task<LoanRow> WalkInAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, MemberRow member, ToolRow tool, DateOnly dueDate,
        DateOnly today, DateTime now)
    {
        await Booking.CheckAsync(connection, transaction, member, tool, today, dueDate, today, walkIn: true);
        var loanId = Ids.New();
        await LoanQueries.InsertAsync(connection, transaction, loanId, tool.Id, member.Id, reservationId: null,
            today, dueDate, tool.DailyFeeCents, tool.DepositCents);
        await PostRentalFeeAsync(connection, transaction, member.Id, loanId, reservationId: null,
            tool.DailyFeeCents, today, dueDate, now);
        return (await LoanQueries.FindAsync(connection, loanId, transaction))!;
    }

    /// <summary>LOAN-2: <c>dailyFeeCents × (dueDate − checkoutDate)</c>, linked to the loan and its reservation.</summary>
    private static Task PostRentalFeeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string memberId, string loanId, string? reservationId,
        long dailyFeeCents, DateOnly checkoutDate, DateOnly dueDate, DateTime now) =>
        LedgerPostings.PostChargeAsync(connection, transaction, memberId, "rental-fee",
            dailyFeeCents * (dueDate.DayNumber - checkoutDate.DayNumber), now, loanId, reservationId);
}
