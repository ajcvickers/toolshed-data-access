namespace Toolshed.Api.Features.Reservations;

/// <summary>The reservation resource (§5).</summary>
public sealed record ReservationResponse(
    string Id,
    string ToolId,
    string MemberId,
    DateOnly StartDate,
    DateOnly EndDate,
    long DailyFeeCents,
    string Status,
    DateTimeOffset CreatedAt,
    string? LoanId);

public static class ReservationStatuses
{
    public const string Reserved = "reserved";
    public const string CheckedOut = "checked-out";
    public const string Cancelled = "cancelled";
    public const string Expired = "expired";
    public static readonly string[] All = [Reserved, CheckedOut, Cancelled, Expired];
}
