using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Http;

namespace Toolshed.Tools;

/// <summary>The tool resource of §4.</summary>
public sealed record ToolResource(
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
    string CreatedAt)
{
    public static ToolResource From(ToolRow row) =>
        new(row.Id, row.AssetTag, row.Name, row.Description, row.Category, row.Tags, row.Condition, row.DailyFeeCents,
            row.DepositCents, row.Retired, Formats.Timestamp(row.CreatedAt));

    /// <summary>ETAG-1: changes whenever any resource property changes.</summary>
    public static string ETagOf(ToolRow row) =>
        ETags.Compute(row.Id, row.AssetTag, row.Name, row.Description, row.Category, row.Tags, row.Condition,
            row.DailyFeeCents, row.DepositCents, row.Retired, row.CreatedAt.Ticks);
}
