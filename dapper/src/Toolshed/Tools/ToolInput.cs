using System.Text.RegularExpressions;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Json;

namespace Toolshed.Tools;

/// <summary>The TOOL-2 properties of a create, import item or patch body, each validated on its own.</summary>
public sealed record ToolInputValues(
    Field<string> AssetTag,
    Field<string> Name,
    Field<string> Description,
    Field<string> Category,
    Field<IReadOnlyList<string>> Tags,
    Field<string> Condition,
    Field<long> DailyFeeCents,
    Field<long> DepositCents);

/// <summary>TOOL-2 validation, shared by create (TOOL-1), patch (TOOL-4) and import (TOOL-6).</summary>
public static partial class ToolInput
{
    public static readonly IReadOnlyList<string> Categories =
        ["automotive", "cleaning", "garden", "hand-tools", "ladders", "other", "power-tools"];

    public static readonly IReadOnlyList<string> Conditions = ["new", "good", "worn", "broken"];

    public const string DefaultCondition = "good";

    /// <summary>
    /// Reads every TOOL-2 property. For a create, the required properties are required and <c>null</c> means "absent" for
    /// the optional ones. For a patch (TOOL-4), every property is optional and <c>null</c> is invalid, except for
    /// <c>description</c>, where it removes the description.
    /// </summary>
    public static ToolInputValues Read(BodyReader body, bool patch)
    {
        var required = !patch;
        var nullable = !patch;
        return new ToolInputValues(
            AssetTag: ReadAssetTag(body, required, nullable),
            Name: ReadName(body, required, nullable),
            Description: ReadDescription(body),
            Category: body.Enum("category", required, Categories, nullable),
            Tags: ReadTags(body, nullable),
            Condition: body.Enum("condition", required: false, Conditions, nullable),
            DailyFeeCents: body.Integer("dailyFeeCents", required, 0, 100_000, nullable),
            DepositCents: body.Integer("depositCents", required, 0, 1_000_000, nullable));
    }

    public static bool IsAssetTag(string value) => AssetTagPattern().IsMatch(value);

    public static bool IsTag(string value) => TagPattern().IsMatch(value);

    /// <summary>A new tool from validated create values, with TOOL-2's defaults.</summary>
    public static ToolRow NewTool(ToolInputValues values, DateTime createdAt) => new()
    {
        Id = Ids.New(),
        AssetTag = values.AssetTag.Value!,
        Name = values.Name.Value!,
        Description = values.Description.Value,
        Category = values.Category.Value!,
        Tags = values.Tags.Value?.ToArray() ?? [],
        Condition = values.Condition.Value ?? DefaultCondition,
        DailyFeeCents = values.DailyFeeCents.Value,
        DepositCents = values.DepositCents.Value,
        Retired = false,
        CreatedAt = createdAt,
    };

    /// <summary><paramref name="tool"/> with the validated patch values applied; absent properties are unchanged (TOOL-4).</summary>
    public static ToolRow Apply(ToolRow tool, ToolInputValues patch) => new()
    {
        Id = tool.Id,
        AssetTag = patch.AssetTag.Value ?? tool.AssetTag,
        Name = patch.Name.Value ?? tool.Name,
        Description = patch.Description.State switch
        {
            FieldState.Value => patch.Description.Value,
            FieldState.Null => null,
            _ => tool.Description,
        },
        Category = patch.Category.Value ?? tool.Category,
        Tags = patch.Tags.Value?.ToArray() ?? tool.Tags,
        Condition = patch.Condition.Value ?? tool.Condition,
        DailyFeeCents = patch.DailyFeeCents.HasValue ? patch.DailyFeeCents.Value : tool.DailyFeeCents,
        DepositCents = patch.DepositCents.HasValue ? patch.DepositCents.Value : tool.DepositCents,
        Retired = tool.Retired,
        CreatedAt = tool.CreatedAt,
    };

    private static Field<string> ReadAssetTag(BodyReader body, bool required, bool nullable)
    {
        var assetTag = body.String("assetTag", required, nullable);
        if (!assetTag.HasValue)
        {
            return assetTag;
        }
        return IsAssetTag(assetTag.Value!)
            ? assetTag with { Value = assetTag.Value!.ToUpperInvariant() }
            : body.Reject<string>("assetTag", "must be 2-4 letters, '-', and 4-6 digits");
    }

    private static Field<string> ReadName(BodyReader body, bool required, bool nullable)
    {
        var name = body.String("name", required, nullable);
        if (!name.HasValue)
        {
            return name;
        }
        var trimmed = TextRules.Trim(name.Value!);
        return TextRules.Length(trimmed) is >= 1 and <= 100
            ? name with { Value = trimmed }
            : body.Reject<string>("name", "must be 1 to 100 characters after trimming");
    }

    private static Field<string> ReadDescription(BodyReader body)
    {
        var description = body.String("description", required: false);
        return description.HasValue && TextRules.Length(description.Value!) > 2000
            ? body.Reject<string>("description", "must be at most 2000 characters")
            : description;
    }

    private static Field<IReadOnlyList<string>> ReadTags(BodyReader body, bool nullable)
    {
        var tags = body.StringArray("tags", required: false, nullable);
        if (!tags.HasValue)
        {
            return tags;
        }
        var distinct = tags.Value!.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (distinct.Count > 10 || !distinct.All(IsTag))
        {
            return body.Reject<IReadOnlyList<string>>("tags", "must be at most 10 distinct tags matching [a-z0-9-]{1,30}");
        }
        return tags with { Value = distinct };
    }

    [GeneratedRegex(@"^[A-Za-z]{2,4}-[0-9]{4,6}\z")]
    private static partial Regex AssetTagPattern();

    [GeneratedRegex(@"^[a-z0-9-]{1,30}\z")]
    private static partial Regex TagPattern();
}
