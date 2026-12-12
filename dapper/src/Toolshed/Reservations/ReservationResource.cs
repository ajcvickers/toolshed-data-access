using Toolshed.Infrastructure;

namespace Toolshed.Reservations;

/// <summary>The reservation resource of §5.</summary>
public sealed record ReservationResource(
    string Id,
    string ToolId,
    string MemberId,
    string StartDate,
    string EndDate,
    long DailyFeeCents,
    string Status,
    string CreatedAt,
    string? LoanId)
{
    public static readonly IReadOnlyList<string> Statuses = ["reserved", "checked-out", "cancelled", "expired"];

    public static ReservationResource From(ReservationRow row) =>
        new(row.Id, row.ToolId, row.MemberId, Formats.Date(row.StartDate), Formats.Date(row.EndDate), row.DailyFeeCents,
            row.Status, Formats.Timestamp(row.CreatedAt), row.LoanId);
}
