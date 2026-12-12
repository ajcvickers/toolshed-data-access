using Npgsql;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Errors;
using Toolshed.Loans;
using Toolshed.Members;
using Toolshed.Tools;

namespace Toolshed.Reservations;

/// <summary>
/// RES-3: the business rules for booking a tool for a member over <c>[start, end)</c>, shared by reservations and walk-in
/// loans. Callers lock with <see cref="LockAsync"/> first, so concurrent bookings of one tool or by one member run one at
/// a time and each sees the others' committed results (RES-4). Also the reservation's own changes: creating it (RES-1) and
/// cancelling it (RES-7).
/// <para>
/// Row locks across the server follow two rules so they can't deadlock. Order: a booking locks member, then tool; an
/// operation on an existing reservation or loan locks that row first, then its tool. Mode: every explicit lock is <c>for no key
/// update</c>, never <c>for update</c>, so a locked member or tool still accepts inserts that reference it (fees, reservations,
/// loans). (Rotating an API key updates a uniquely indexed column, which PostgreSQL locks as a key update; see
/// ARCHITECTURE.md.)
/// </para>
/// </summary>
public static class Booking
{
    public const long BalanceLimitCents = 5000;
    public const int ActiveItemLimit = 3;

    /// <summary>
    /// Finds and locks the member row, then the tool row — the one lock order for every booking, so no two bookings can
    /// deadlock. A <c>null</c> ID (an input that failed validation) is skipped. Returns <c>null</c> for a row that doesn't
    /// exist.
    /// </summary>
    public static async Task<(MemberRow? Member, ToolRow? Tool)> LockAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string? memberId, string? toolId)
    {
        var member = memberId is null ? null : await MemberQueries.FindForUpdateAsync(connection, memberId, transaction);
        var tool = toolId is null ? null : await ToolQueries.FindForUpdateAsync(connection, toolId, transaction);
        return (member, tool);
    }

    /// <summary>
    /// Applies RES-3 rules 1–5, in order, throwing the first one broken. For a walk-in loan (LOAN-1), rule 1 also refuses a
    /// tool that has an active loan.
    /// </summary>
    public static async Task CheckAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, MemberRow member, ToolRow tool,
        DateOnly start, DateOnly end, DateOnly today, bool walkIn = false)
    {
        if (tool.Retired || tool.Condition == "broken"
            || (walkIn && await LoanQueries.ToolHasActiveLoanAsync(connection, tool.Id, transaction)))
        {
            throw Problem.ToolUnavailable();
        }
        if (member.Status == "suspended")
        {
            throw Problem.MemberSuspended();
        }
        if (member.BalanceCents > BalanceLimitCents)
        {
            throw Problem.BalanceLimitExceeded();
        }
        if (await ReservationQueries.CountActiveItemsAsync(connection, transaction, member.Id, today) >= ActiveItemLimit)
        {
            throw Problem.ActiveLimitExceeded();
        }
        if (await ReservationQueries.OverlapsBlockingIntervalAsync(connection, transaction, tool.Id, start, end, today))
        {
            throw Problem.ReservationConflict();
        }
    }

    /// <summary>
    /// RES-1: books <paramref name="tool"/> for <paramref name="member"/> over <c>[start, end)</c> under the RES-3 rules, at
    /// the tool's current fee (FEE-1). The caller holds the <see cref="LockAsync"/> locks.
    /// </summary>
    public static async Task<ReservationRow> ReserveAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, MemberRow member, ToolRow tool,
        DateOnly start, DateOnly end, DateOnly today, DateTime now)
    {
        await CheckAsync(connection, transaction, member, tool, start, end, today);
        var reservation = new ReservationRow
        {
            Id = Ids.New(),
            ToolId = tool.Id,
            MemberId = member.Id,
            StartDate = start,
            EndDate = end,
            DailyFeeCents = tool.DailyFeeCents, // FEE-1
            Status = "reserved",
            CreatedAt = now,
        };
        await ReservationQueries.InsertAsync(connection, transaction, reservation);
        return reservation;
    }

    /// <summary>
    /// RES-7: cancels a <c>reserved</c> reservation; its owner only before its start date, staff at any date. Anything else
    /// is 409 <c>invalid-state</c>. The caller holds the reservation's row lock, so of concurrent cancels (or a cancel and a
    /// checkout) one wins.
    /// </summary>
    public static async Task CancelAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, ReservationRow reservation, bool byStaff, DateOnly today)
    {
        if (reservation.Status != "reserved" || (!byStaff && today >= reservation.StartDate))
        {
            throw Problem.InvalidState();
        }
        await ReservationQueries.CancelAsync(connection, transaction, reservation.Id);
    }
}
