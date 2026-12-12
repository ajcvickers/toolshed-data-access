using Toolshed.Infrastructure;

namespace Toolshed.Ledger;

/// <summary>The ledger entry resource of §10.</summary>
public sealed record LedgerEntryResource(
    string Id,
    string MemberId,
    string Type,
    long AmountCents,
    string PostedAt,
    string? LoanId,
    string? ReservationId,
    string? WaivesEntryId)
{
    public static LedgerEntryResource From(LedgerEntryRow row) =>
        new(row.Id, row.MemberId, row.Type, row.AmountCents, Formats.Timestamp(row.PostedAt), row.LoanId, row.ReservationId,
            row.WaivesEntryId);
}
