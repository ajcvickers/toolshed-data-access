namespace Toolshed.Loans;

/// <summary>A loan as read by <see cref="LoanQueries.SelectLoan"/>, with its tool's and member's current summary values.</summary>
public sealed class LoanRow
{
    public required string Id { get; init; }
    public required string ToolId { get; init; }
    public required string ToolAssetTag { get; init; }
    public required string ToolName { get; init; }
    public required string MemberId { get; init; }
    public required string MemberDisplayName { get; init; }
    public string? ReservationId { get; init; }
    public required DateOnly CheckoutDate { get; init; }
    public required DateOnly DueDate { get; init; }
    public DateOnly? ReturnedDate { get; init; }
    public string? ReturnCondition { get; init; }
    public required long DailyFeeCents { get; init; }
    public required long DepositCents { get; init; }
    public required string DepositStatus { get; init; }
    public required string Status { get; init; }
}
