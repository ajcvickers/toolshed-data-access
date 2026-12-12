using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

/// <summary>Fee arithmetic (LOAN-2, LOAN-4, REP-2). Amounts are exact integers (GEN-5).</summary>
public static class Fees
{
    public const int LateFeeMultiplier = 2;

    /// <summary>LOAN-2: <c>dailyFee × (due − checkout)</c>.</summary>
    public static long Rental(long dailyFeeCents, DateOnly checkout, DateOnly due) =>
        dailyFeeCents * Dates.DaysBetween(checkout, due);

    /// <summary>LOAN-4: <c>2 × dailyFee × (today − due)</c> when returned after the due date, otherwise 0.</summary>
    public static long Late(long dailyFeeCents, DateOnly due, DateOnly today) =>
        today > due ? LateFeeMultiplier * dailyFeeCents * Dates.DaysBetween(due, today) : 0;
}
