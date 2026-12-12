using Npgsql;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Ledger;

/// <summary>The rules for posting ledger entries (§10): charges, payments and waivers.</summary>
public static class LedgerPostings
{
    /// <summary>
    /// Posts a charge (<c>rental-fee</c> or <c>late-fee</c>) with its links (LED-2). A charge of 0 is not posted (FEE-2).
    /// </summary>
    public static Task PostChargeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string memberId, string type, long amountCents,
        DateTime postedAt, string? loanId, string? reservationId) =>
        amountCents == 0
            ? Task.CompletedTask
            : LedgerQueries.InsertAsync(connection, transaction, new LedgerEntryRow
            {
                Id = Ids.New(),
                MemberId = memberId,
                Type = type,
                AmountCents = amountCents,
                PostedAt = postedAt,
                LoanId = loanId,
                ReservationId = reservationId,
            });

    /// <summary>LED-4: a <c>payment</c> entry of <c>-amountCents</c>, with no links.</summary>
    public static async Task<LedgerEntryRow> PayAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string memberId, long amountCents, DateTime now)
    {
        var entry = new LedgerEntryRow { Id = Ids.New(), MemberId = memberId, Type = "payment", AmountCents = -amountCents, PostedAt = now };
        await LedgerQueries.InsertAsync(connection, transaction, entry);
        return entry;
    }

    /// <summary>
    /// LED-5: waives a <c>late-fee</c> or <c>no-show-fee</c> once, posting a <c>waiver</c> of the negated amount with the
    /// entry's links; anything else is 409 <c>invalid-state</c>. The caller holds the entry's row lock, so concurrent waives
    /// have one winner; the unique <c>waives_entry_id</c> is the backstop.
    /// </summary>
    public static async Task<LedgerEntryRow> WaiveAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LedgerEntryRow entry, DateTime now)
    {
        if (entry.Type is not ("late-fee" or "no-show-fee") || await LedgerQueries.IsWaivedAsync(connection, transaction, entry.Id))
        {
            throw Problem.InvalidState();
        }
        var waiver = new LedgerEntryRow
        {
            Id = Ids.New(),
            MemberId = entry.MemberId,
            Type = "waiver",
            AmountCents = -entry.AmountCents,
            PostedAt = now,
            LoanId = entry.LoanId,
            ReservationId = entry.ReservationId,
            WaivesEntryId = entry.Id,
        };
        try
        {
            await LedgerQueries.InsertAsync(connection, transaction, waiver);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw Problem.InvalidState();
        }
        return waiver;
    }
}
