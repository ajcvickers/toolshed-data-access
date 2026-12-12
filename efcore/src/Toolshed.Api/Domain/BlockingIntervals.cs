using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;

namespace Toolshed.Api.Domain;

/// <summary>
/// RES-6: a tool is blocked by each reserved reservation [startDate, endDate) and by each active loan
/// [checkoutDate, max(dueDate, today + 1)), so an overdue loan keeps blocking until it is returned.
/// </summary>
public static class BlockingIntervals
{
    /// <summary>True when any blocking interval of the tool overlaps [from, to).</summary>
    public static async Task<bool> OverlapsAsync(ToolshedDb db, string toolId, DateOnly from, DateOnly to, DateOnly today)
    {
        var loanEndFloor = today.AddDays(1);
        // An active loan's interval ends at max(dueDate, today + 1); it overlaps [from, to) when it starts before `to`
        // and that end is after `from`.
        var loanEndsAfterFrom = loanEndFloor > from;
        return await db.Reservations.AnyAsync(r =>
                   r.ToolId == toolId && r.Status == ReservationStatus.Reserved && r.StartDate < to && r.EndDate > from)
               || await db.Loans.AnyAsync(l =>
                   l.ToolId == toolId && l.Status == LoanStatus.Active && l.CheckoutDate < to
                   && (l.DueDate > from || loanEndsAfterFrom));
    }

    /// <summary>Tools that are not broken, not retired and have no blocking interval overlapping [from, to) (TOOL-7).</summary>
    public static IQueryable<Tool> WhereFree(IQueryable<Tool> tools, ToolshedDb db, DateOnly from, DateOnly to, DateOnly today)
    {
        var loanEndsAfterFrom = today.AddDays(1) > from;
        return tools.Where(t =>
            t.Condition != ToolCondition.Broken && !t.Retired
            && !db.Reservations.Any(r =>
                r.ToolId == t.Id && r.Status == ReservationStatus.Reserved && r.StartDate < to && r.EndDate > from)
            && !db.Loans.Any(l =>
                l.ToolId == t.Id && l.Status == LoanStatus.Active && l.CheckoutDate < to
                && (l.DueDate > from || loanEndsAfterFrom)));
    }

    /// <summary>
    /// TOOL-8: the tool's blocking intervals that overlap [from, to), clipped to it, sorted by from, then to,
    /// then kind (loan first). Overlapping or adjacent intervals are not merged.
    /// </summary>
    public static async Task<List<BusyInterval>> ListAsync(ToolshedDb db, string toolId, DateOnly from, DateOnly to, DateOnly today)
    {
        var reservations = await db.Reservations.AsNoTracking()
            .Where(r => r.ToolId == toolId && r.Status == ReservationStatus.Reserved && r.StartDate < to && r.EndDate > from)
            .Select(r => new { r.StartDate, r.EndDate })
            .ToListAsync();
        var loans = await db.Loans.AsNoTracking()
            .Where(l => l.ToolId == toolId && l.Status == LoanStatus.Active && l.CheckoutDate < to)
            .Select(l => new { l.CheckoutDate, l.DueDate })
            .ToListAsync();

        var intervals = reservations.Select(r => (Start: r.StartDate, End: r.EndDate, Kind: BusyInterval.Reservation))
            .Concat(loans.Select(l => (Start: l.CheckoutDate, End: Max(l.DueDate, today.AddDays(1)), Kind: BusyInterval.Loan)))
            .Where(i => i.Start < to && i.End > from)
            .Select(i => new BusyInterval(Max(i.Start, from), Min(i.End, to), i.Kind));
        return intervals
            .OrderBy(i => i.From).ThenBy(i => i.To).ThenBy(i => i.Kind, StringComparer.Ordinal)
            .ToList();
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}

public sealed record BusyInterval(DateOnly From, DateOnly To, string Kind)
{
    public const string Loan = "loan";
    public const string Reservation = "reservation";
}
