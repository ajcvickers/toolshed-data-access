using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

public sealed record ToolDto(
    string Id, string AssetTag, string Name, string? Description, string Category, string[] Tags, string Condition,
    long DailyFeeCents, long DepositCents, bool Retired, string CreatedAt)
{
    public static ToolDto From(Tool tool) => new(
        tool.Id, tool.AssetTag, tool.Name, tool.Description, WireEnum.Name(tool.Category), tool.Tags,
        WireEnum.Name(tool.Condition), tool.DailyFeeCents, tool.DepositCents, tool.Retired, Wire.Timestamp(tool.CreatedAt));
}
