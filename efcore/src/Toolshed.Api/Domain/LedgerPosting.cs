using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Domain;

public static class LedgerPosting
{
    /// <summary>A charge entry, or null when its amount is 0 (FEE-2: zero charges are not posted).</summary>
    public static LedgerEntry? Charge(LedgerType type, long amountCents, string memberId, DateTimeOffset postedAt,
        string? loanId, string? reservationId, string toolId) =>
        amountCents == 0
            ? null
            : new LedgerEntry
            {
                Id = Ids.New(),
                MemberId = memberId,
                Type = type,
                AmountCents = amountCents,
                PostedAt = postedAt,
                LoanId = loanId,
                ReservationId = reservationId,
                ToolId = toolId,
            };
}

public static class Fees
{
    /// <summary>LOAN-2: dailyFeeCents × (dueDate − checkoutDate).</summary>
    public static long Rental(long dailyFeeCents, DateOnly checkoutDate, DateOnly dueDate) =>
        dailyFeeCents * Dates.DaysBetween(checkoutDate, dueDate);

    /// <summary>LOAN-4: 2 × dailyFeeCents × (today − dueDate) when returned after the due date, else 0.</summary>
    public static long Late(long dailyFeeCents, DateOnly dueDate, DateOnly today) =>
        today > dueDate ? 2 * dailyFeeCents * Dates.DaysBetween(dueDate, today) : 0;

    /// <summary>RES-8: one day's fee for a reservation that expired without being checked out.</summary>
    public static long NoShow(long dailyFeeCents) => dailyFeeCents;
}
