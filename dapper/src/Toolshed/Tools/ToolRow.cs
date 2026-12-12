namespace Toolshed.Tools;

/// <summary>A tool as read by <see cref="ToolQueries.SelectTool"/>.</summary>
public sealed class ToolRow
{
    public required string Id { get; init; }
    public required string AssetTag { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required string Category { get; init; }
    public required string[] Tags { get; init; }
    public required string Condition { get; init; }
    public required long DailyFeeCents { get; init; }
    public required long DepositCents { get; init; }
    public required bool Retired { get; init; }
    public required DateTime CreatedAt { get; init; }
}
