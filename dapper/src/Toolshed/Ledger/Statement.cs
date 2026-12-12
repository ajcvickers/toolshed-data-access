using Npgsql;

namespace Toolshed.Ledger;

/// <summary>
/// LED-6: a member's entries posted in <c>[from 00:00Z, (to + 1) 00:00Z)</c>, the balance before them, and the running
/// balance after each.
/// </summary>
public sealed record Statement(long OpeningBalanceCents, IReadOnlyList<Statement.Line> Entries, long ClosingBalanceCents)
{
    /// <summary>A ledger entry in a statement: every entry property plus the running balance after it.</summary>
    public sealed record Line(
        string Id, string MemberId, string Type, long AmountCents, string PostedAt, string? LoanId, string? ReservationId,
        string? WaivesEntryId, long BalanceAfterCents);

    /// <summary>Reads the statement. Run it in a repeatable-read transaction, so the balances add up.</summary>
    public static async Task<Statement> ReadAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string memberId, DateOnly from, DateOnly to)
    {
        var opening = await LedgerQueries.BalanceBeforeAsync(connection, transaction, memberId, from);
        var balance = opening;
        var lines = new List<Line>();
        foreach (var row in await LedgerQueries.ListPostedAsync(connection, transaction, memberId, from, to))
        {
            balance += row.AmountCents;
            var entry = LedgerEntryResource.From(row);
            lines.Add(new(entry.Id, entry.MemberId, entry.Type, entry.AmountCents, entry.PostedAt, entry.LoanId,
                entry.ReservationId, entry.WaivesEntryId, balance));
        }
        return new Statement(opening, lines, balance);
    }
}
