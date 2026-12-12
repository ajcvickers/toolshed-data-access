using Toolshed.Infrastructure;

namespace Toolshed.Loans;

/// <summary>The loan resource of §6. <c>tool</c> and <c>member</c> carry current values.</summary>
public sealed record LoanResource(
    string Id,
    LoanResource.ToolSummary Tool,
    LoanResource.MemberSummary Member,
    string? ReservationId,
    string CheckoutDate,
    string DueDate,
    string? ReturnedDate,
    string? ReturnCondition,
    long DailyFeeCents,
    long DepositCents,
    string DepositStatus,
    string Status)
{
    public static readonly IReadOnlyList<string> Statuses = ["active", "returned"];

    public sealed record ToolSummary(string Id, string AssetTag, string Name);

    public sealed record MemberSummary(string Id, string DisplayName);

    public static LoanResource From(LoanRow row) =>
        new(row.Id,
            new ToolSummary(row.ToolId, row.ToolAssetTag, row.ToolName),
            new MemberSummary(row.MemberId, row.MemberDisplayName),
            row.ReservationId,
            Formats.Date(row.CheckoutDate),
            Formats.Date(row.DueDate),
            row.ReturnedDate is { } returned ? Formats.Date(returned) : null,
            row.ReturnCondition,
            row.DailyFeeCents,
            row.DepositCents,
            row.DepositStatus,
            row.Status);
}
