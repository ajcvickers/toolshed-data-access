using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Ledger;

public sealed record LedgerEntryDto(
    string Id, string MemberId, string Type, long AmountCents, string PostedAt, string? LoanId, string? ReservationId,
    string? WaivesEntryId)
{
    public static LedgerEntryDto From(LedgerEntry e) => new(
        e.Id, e.MemberId, WireEnum.Name(e.Type), e.AmountCents, Wire.Timestamp(e.PostedAt), e.LoanId, e.ReservationId,
        e.WaivesEntryId);
}
