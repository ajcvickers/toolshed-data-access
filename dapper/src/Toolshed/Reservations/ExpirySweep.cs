using Dapper;
using Npgsql;

namespace Toolshed.Reservations;

/// <summary>
/// RES-8: a <c>reserved</c> reservation not checked out by the end of its start date becomes <c>expired</c> once
/// <c>today &gt; startDate</c>, and a <c>no-show-fee</c> of one day's fee is posted at 00:00:00Z on <c>startDate + 1</c>
/// (FEE-2: not when the fee is 0). Applied lazily before each request, as of the current clock.
/// </summary>
public static class ExpirySweep
{
    /// <summary>
    /// Expires every overdue reservation and posts its fee, in one statement. The UPDATE only matches rows that are still
    /// <c>reserved</c>, and a concurrent sweep waits for the row lock and then skips the row, so each fee is posted once.
    /// </summary>
    public static Task RunAsync(NpgsqlConnection connection, DateOnly today) =>
        connection.ExecuteAsync("""
            with expired as (
                update reservations
                set status = 'expired'
                where status = 'reserved' and start_date < @today
                returning id, member_id, start_date, daily_fee_cents
            )
            insert into ledger_entries (id, member_id, type, amount_cents, posted_at, loan_id, reservation_id, waives_entry_id)
            select replace(uuidv7()::text, '-', ''), member_id, 'no-show-fee', daily_fee_cents,
                   (start_date + 1)::timestamp at time zone 'UTC', null, id, null
            from expired
            where daily_fee_cents > 0
            """,
            new { today });
}
