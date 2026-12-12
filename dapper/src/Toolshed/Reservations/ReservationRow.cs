namespace Toolshed.Reservations;

/// <summary>A reservation as read by <see cref="ReservationQueries.SelectReservation"/>.</summary>
public sealed class ReservationRow
{
    public required string Id { get; init; }
    public required string ToolId { get; init; }
    public required string MemberId { get; init; }
    public required DateOnly StartDate { get; init; }
    public required DateOnly EndDate { get; init; }
    public required long DailyFeeCents { get; init; }
    public required string Status { get; init; }
    public required DateTime CreatedAt { get; init; }
    public string? LoanId { get; init; }
}
