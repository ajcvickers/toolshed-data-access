using Npgsql;
using Toolshed.Api.Features.Members;
using Toolshed.Api.Features.Tools;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

/// <summary>RES-3 booking rules, shared by reservations and walk-in loans (LOAN-1).</summary>
public static class ReservationRules
{
    public const long BalanceLimitCents = 5000;
    public const int ActiveItemLimit = 3;

    /// <summary>
    /// Checks rules 1–5 in order for booking <paramref name="tool"/> for <paramref name="member"/> over
    /// <c>[from, to)</c>. The caller must hold the member's and then the tool's row lock, so that concurrent
    /// bookings for the same member or tool are serialized (RES-4).
    /// </summary>
    /// <remarks>
    /// Row locks everywhere are <c>FOR NO KEY UPDATE</c>, not <c>FOR UPDATE</c>: inserting a loan or ledger entry
    /// takes a foreign-key <c>KEY SHARE</c> lock on the member, which <c>FOR UPDATE</c> would block. A checkout or
    /// return (reservation/loan, then tool, then inserts referencing the member) racing a booking (member, then
    /// tool) would otherwise deadlock.
    /// </remarks>
    public static async Task CheckBookingAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, MemberRow member, ToolRow tool,
        DateOnly from, DateOnly to, DateOnly today, bool walkIn)
    {
        if (tool.Retired || tool.Fields.Condition == Conditions.Broken
            || (walkIn && await HasActiveLoanAsync(conn, tx, tool.Id)))
            throw Problems.Conflict(ProblemTypes.ToolUnavailable);

        if (member.Status == MemberStatuses.Suspended)
            throw Problems.MemberSuspended();

        if (member.BalanceCents > BalanceLimitCents)
            throw Problems.Conflict(ProblemTypes.BalanceLimitExceeded);

        var activeItems = await conn.ScalarAsync<long>("""
            SELECT (SELECT count(*) FROM reservations WHERE member_id = @memberId AND status = 'reserved')
                 + (SELECT count(*) FROM loans WHERE member_id = @memberId AND status = 'active')
            """, tx, ("memberId", member.Id));
        if (activeItems >= ActiveItemLimit)
            throw Problems.Conflict(ProblemTypes.ActiveLimitExceeded);

        if (await BlockingIntervals.OverlapExistsAsync(conn, tx, tool.Id, from, to, today))
            throw Problems.Conflict(ProblemTypes.ReservationConflict);
    }

    public static Task<bool> HasActiveLoanAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string toolId) =>
        conn.ScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM loans WHERE tool_id = @toolId AND status = 'active')", tx, ("toolId", toolId));
}
