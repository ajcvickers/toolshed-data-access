using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Ledger;

public static class LedgerTypes
{
    public const string RentalFee = "rental-fee";
    public const string LateFee = "late-fee";
    public const string NoShowFee = "no-show-fee";
    public const string Payment = "payment";
    public const string Waiver = "waiver";
    public static readonly string[] All = [RentalFee, LateFee, NoShowFee, Payment, Waiver];
}

/// <summary>Posts the charges that checkouts, returns and expiry produce.</summary>
public static class LedgerPosting
{
    /// <summary>Posts a charge (FEE-2: a charge of 0 is not posted). Returns the entry id, or null when nothing was posted.</summary>
    public static async Task<string?> PostChargeAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string memberId, string type, long amountCents,
        DateTimeOffset postedAt, string? loanId, string? reservationId)
    {
        if (amountCents == 0) return null;
        var entry = new LedgerEntryResponse(Ids.NewId(), memberId, type, amountCents, postedAt, loanId, reservationId, null);
        await LedgerQueries.InsertAsync(conn, tx, entry);
        return entry.Id;
    }
}
