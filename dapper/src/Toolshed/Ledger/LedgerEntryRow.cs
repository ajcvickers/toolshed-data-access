namespace Toolshed.Ledger;

/// <summary>A ledger entry as read by <see cref="LedgerQueries.SelectEntry"/>.</summary>
public sealed class LedgerEntryRow
{
    public required string Id { get; init; }
    public required string MemberId { get; init; }
    public required string Type { get; init; }
    public required long AmountCents { get; init; }
    public required DateTime PostedAt { get; init; }
    public string? LoanId { get; init; }
    public string? ReservationId { get; init; }
    public string? WaivesEntryId { get; init; }
}
