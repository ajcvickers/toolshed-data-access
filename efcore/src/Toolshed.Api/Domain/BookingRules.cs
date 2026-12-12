using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Domain;

/// <summary>
/// RES-3 rules 2–5, shared by reservations and walk-in loans. Rule 1 (tool availability) stays with the caller,
/// because walk-ins extend it. Callers hold the member and tool row locks, which makes rules 4 and 5 hold under
/// concurrent requests (RES-4).
/// </summary>
public static class BookingRules
{
    public const long BalanceLimitCents = 5000;
    public const int MaxActiveItems = 3;

    public static async Task<ProblemType?> CheckAsync(ToolshedDb db, Member member, string toolId,
        DateOnly from, DateOnly to, DateOnly today)
    {
        if (member.Status == MemberStatus.Suspended) return ProblemType.MemberSuspended;

        var balance = await db.LedgerEntries.Where(e => e.MemberId == member.Id).SumAsync(e => (long?)e.AmountCents) ?? 0;
        if (balance > BalanceLimitCents) return ProblemType.BalanceLimitExceeded;

        var activeItems =
            await db.Reservations.CountAsync(r => r.MemberId == member.Id && r.Status == ReservationStatus.Reserved)
            + await db.Loans.CountAsync(l => l.MemberId == member.Id && l.Status == LoanStatus.Active);
        if (activeItems >= MaxActiveItems) return ProblemType.ActiveLimitExceeded;

        if (await BlockingIntervals.OverlapsAsync(db, toolId, from, to, today)) return ProblemType.ReservationConflict;
        return null;
    }
}
