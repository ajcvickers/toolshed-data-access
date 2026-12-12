namespace Toolshed.Api.Features.Loans;

public sealed record ToolSummary(string Id, string AssetTag, string Name);

public sealed record MemberSummary(string Id, string DisplayName);

/// <summary>The loan resource (§6). <c>tool</c> and <c>member</c> carry current values.</summary>
public sealed record LoanResponse(
    string Id,
    ToolSummary Tool,
    MemberSummary Member,
    string? ReservationId,
    DateOnly CheckoutDate,
    DateOnly DueDate,
    DateOnly? ReturnedDate,
    string? ReturnCondition,
    long DailyFeeCents,
    long DepositCents,
    string DepositStatus,
    string Status);

public static class LoanStatuses
{
    public const string Active = "active";
    public const string Returned = "returned";
    public static readonly string[] All = [Active, Returned];
}

public static class DepositStatuses
{
    public const string Held = "held";
    public const string Released = "released";
    public const string Forfeited = "forfeited";
    public static readonly string[] All = [Held, Released, Forfeited];
}
