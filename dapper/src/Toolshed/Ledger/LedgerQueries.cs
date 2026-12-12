using Dapper;
using Npgsql;
using Toolshed.Infrastructure;

namespace Toolshed.Ledger;

/// <summary>The SQL for <c>ledger_entries</c>.</summary>
public static class LedgerQueries
{
    /// <summary>Selects <see cref="LedgerEntryRow"/> columns from <c>ledger_entries e</c>.</summary>
    public const string SelectEntry = """
        select e.id, e.member_id, e.type, e.amount_cents, e.posted_at, e.loan_id, e.reservation_id, e.waives_entry_id
        from ledger_entries e
        """;

    /// <summary>Locks the entry row for the rest of <paramref name="transaction"/>, so concurrent waives serialize (LED-5).</summary>
    public static Task<LedgerEntryRow?> FindForUpdateAsync(NpgsqlConnection connection, string id, NpgsqlTransaction transaction) =>
        !Ids.CouldExist(id)
            ? Task.FromResult<LedgerEntryRow?>(null)
            : connection.QuerySingleOrDefaultAsync<LedgerEntryRow>(
                $"{SelectEntry} where e.id = @id for no key update", new { id }, transaction);

    /// <summary>Inserts <paramref name="entry"/>. Entries are never changed or deleted afterwards (LED-1).</summary>
    public static Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, LedgerEntryRow entry) =>
        connection.ExecuteAsync("""
            insert into ledger_entries (id, member_id, type, amount_cents, posted_at, loan_id, reservation_id, waives_entry_id)
            values (@Id, @MemberId, @Type, @AmountCents, @PostedAt, @LoanId, @ReservationId, @WaivesEntryId)
            """,
            entry,
            transaction);

    /// <summary>Whether a waiver of entry <paramref name="id"/> exists.</summary>
    public static Task<bool> IsWaivedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string id) =>
        connection.ExecuteScalarAsync<bool>(
            "select exists (select 1 from ledger_entries where waives_entry_id = @id)", new { id }, transaction);

    /// <summary>The member's balance from the entries posted before 00:00Z on <paramref name="day"/>.</summary>
    public static Task<long> BalanceBeforeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string memberId, DateOnly day) =>
        connection.ExecuteScalarAsync<long>("""
            select coalesce(sum(amount_cents), 0)::bigint from ledger_entries
            where member_id = @memberId and posted_at < (@day::date)::timestamp at time zone 'UTC'
            """, new { memberId, day }, transaction);

    /// <summary>
    /// The member's entries posted in <c>[from 00:00Z, (to + 1) 00:00Z)</c>, by <c>postedAt</c> then <c>id</c> (LED-6). The
    /// bounds are computed in SQL, so <c>to = 9999-12-31</c> cannot overflow in .NET.
    /// </summary>
    public static Task<IEnumerable<LedgerEntryRow>> ListPostedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string memberId, DateOnly from, DateOnly to) =>
        connection.QueryAsync<LedgerEntryRow>($"""
            {SelectEntry}
            where e.member_id = @memberId
              and e.posted_at >= (@from::date)::timestamp at time zone 'UTC'
              and e.posted_at < (@to::date + 1)::timestamp at time zone 'UTC'
            order by e.posted_at, e.id
            """, new { memberId, from, to }, transaction);
}
