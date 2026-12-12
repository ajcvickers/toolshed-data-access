namespace Toolshed.Api.Features.Tools;

/// <summary>The tool resource (§4).</summary>
public sealed record ToolResponse(
    string Id,
    string AssetTag,
    string Name,
    string? Description,
    string Category,
    IReadOnlyList<string> Tags,
    string Condition,
    long DailyFeeCents,
    long DepositCents,
    bool Retired,
    DateTimeOffset CreatedAt);
