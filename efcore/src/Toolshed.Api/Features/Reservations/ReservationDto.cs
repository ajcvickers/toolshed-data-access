using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

public sealed record ReservationDto(
    string Id, string ToolId, string MemberId, string StartDate, string EndDate, long DailyFeeCents, string Status,
    string CreatedAt, string? LoanId)
{
    public static ReservationDto From(Reservation r) => new(
        r.Id, r.ToolId, r.MemberId, Wire.Date(r.StartDate), Wire.Date(r.EndDate), r.DailyFeeCents,
        WireEnum.Name(r.Status), Wire.Timestamp(r.CreatedAt), r.LoanId);
}
