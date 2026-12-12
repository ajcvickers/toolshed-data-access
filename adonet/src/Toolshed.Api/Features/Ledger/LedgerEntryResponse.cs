using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Ledger;

/// <summary>The ledger entry resource (§10).</summary>
public sealed record LedgerEntryResponse(
    string Id,
    string MemberId,
    string Type,
    long AmountCents,
    DateTimeOffset PostedAt,
    string? LoanId,
    string? ReservationId,
    string? WaivesEntryId);

public static class LedgerQueries
{
    public const string Columns =
        "e.id, e.member_id, e.type, e.amount_cents, e.posted_at, e.loan_id, e.reservation_id, e.waives_entry_id";

    public static async Task<LedgerEntryResponse?> GetAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, string id, bool forUpdate = false)
    {
        await using var reader = await conn.Sql(
                $"SELECT {Columns} FROM ledger_entries e WHERE e.id = @id" + (forUpdate ? " FOR NO KEY UPDATE" : ""), tx, ("id", id))
            .ExecuteReaderAsync();
        return await reader.ReadAsync() ? Read(reader) : null;
    }

    /// <summary>Writes an entry. Entries are immutable once written (LED-1).</summary>
    public static async Task InsertAsync(NpgsqlConnection conn, NpgsqlTransaction tx, LedgerEntryResponse e) =>
        await conn.ExecAsync("""
            INSERT INTO ledger_entries (id, member_id, type, amount_cents, posted_at, loan_id, reservation_id, waives_entry_id)
            VALUES (@id, @memberId, @type, @amount, @postedAt, @loanId, @reservationId, @waives)
            """, tx, ("id", e.Id), ("memberId", e.MemberId), ("type", e.Type), ("amount", e.AmountCents),
            ("postedAt", e.PostedAt), ("loanId", e.LoanId), ("reservationId", e.ReservationId), ("waives", e.WaivesEntryId));

    public static LedgerEntryResponse Read(NpgsqlDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("id")),
        reader.GetString(reader.GetOrdinal("member_id")),
        reader.GetString(reader.GetOrdinal("type")),
        reader.GetInt64(reader.GetOrdinal("amount_cents")),
        reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("posted_at")),
        reader.Get<string>("loan_id"),
        reader.Get<string>("reservation_id"),
        reader.Get<string>("waives_entry_id"));
}
