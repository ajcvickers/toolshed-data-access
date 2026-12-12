using System.Text.Json;
using System.Text.RegularExpressions;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>The tool properties of a create, import item or patch, after validation (TOOL-2, TOOL-4).</summary>
public sealed record ToolFields(
    Input<string> AssetTag,
    Input<string> Name,
    Input<string> Description,
    Input<ToolCategory> Category,
    Input<string[]> Tags,
    Input<ToolCondition> Condition,
    Input<long> DailyFeeCents,
    Input<long> DepositCents);

public static partial class ToolRules
{
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 2000;
    public const int MaxTags = 10;
    public const long MaxDailyFeeCents = 100_000;
    public const long MaxDepositCents = 1_000_000;

    [GeneratedRegex(@"^[A-Za-z]{2,4}-[0-9]{4,6}\z")]
    public static partial Regex AssetTagPattern();

    [GeneratedRegex(@"^[a-z0-9-]{1,30}\z")]
    public static partial Regex TagPattern();

    /// <summary>
    /// Reads and validates tool properties. Errors are keyed prefix + property name (the prefix is "tools[i]."
    /// for imports). On create, required properties must be present; on patch, null is invalid for everything
    /// except description, which null removes.
    /// </summary>
    public static ToolFields Read(JsonBody body, Errors errors, string prefix, bool isPatch)
    {
        string Key(string name) => prefix + name;

        Input<T> Required<T>(Input<T> input, string name)
        {
            if (isPatch ? input.Presence == Presence.Null : input.Missing)
            {
                errors.Add(Key(name), isPatch ? "must not be null." : "is required.");
                return Input<T>.Invalid;
            }
            return input;
        }

        Input<T> NotNullOnPatch<T>(Input<T> input, string name)
        {
            if (isPatch && input.Presence == Presence.Null)
            {
                errors.Add(Key(name), "must not be null.");
                return Input<T>.Invalid;
            }
            return input;
        }

        var assetTag = Required(body.String("assetTag", errors, Key("assetTag")), "assetTag");
        if (assetTag.Ok)
        {
            assetTag = AssetTagPattern().IsMatch(assetTag.Value)
                ? Input<string>.Of(assetTag.Value.ToUpperInvariant())
                : Invalid<string>(errors, Key("assetTag"), "must match AAAA-000000 (2–4 letters, 4–6 digits).");
        }

        var name = Required(body.String("name", errors, Key("name")), "name");
        if (name.Ok)
        {
            var trimmed = Text.Trim(name.Value);
            name = Text.Length(trimmed) is >= 1 and <= MaxNameLength
                ? Input<string>.Of(trimmed)
                : Invalid<string>(errors, Key("name"), "must be 1 to 100 characters after trimming.");
        }

        var description = body.String("description", errors, Key("description"));
        if (description.Ok && Text.Length(description.Value) > MaxDescriptionLength)
            description = Invalid<string>(errors, Key("description"), "must be at most 2000 characters.");

        var category = Required(body.Enum<ToolCategory>("category", errors, Key("category")), "category");
        var tags = NotNullOnPatch(ReadTags(body, errors, Key("tags")), "tags");
        var condition = NotNullOnPatch(body.Enum<ToolCondition>("condition", errors, Key("condition")), "condition");
        var dailyFee = Required(body.Integer("dailyFeeCents", errors, 0, MaxDailyFeeCents, Key("dailyFeeCents")), "dailyFeeCents");
        var deposit = Required(body.Integer("depositCents", errors, 0, MaxDepositCents, Key("depositCents")), "depositCents");

        return new ToolFields(assetTag, name, description, category, tags, condition, dailyFee, deposit);
    }

    /// <summary>A new tool from validated create fields; absent optional properties take their defaults.</summary>
    public static Tool Create(ToolFields fields, DateTimeOffset now)
    {
        var tool = new Tool
        {
            Id = Ids.New(),
            AssetTag = fields.AssetTag.Value,
            Name = "",
            NameLower = "",
            CreatedAt = now,
            Condition = ToolCondition.Good,
        };
        Apply(tool, fields);
        return tool;
    }

    /// <summary>
    /// Applies the present properties to the tool. Setting a property to its current value is no change, so the
    /// version (ETag) moves only for real changes (VersionBumper).
    /// </summary>
    public static void Apply(Tool tool, ToolFields fields)
    {
        if (fields.AssetTag.Ok) tool.AssetTag = fields.AssetTag.Value;
        if (fields.Name.Ok)
        {
            tool.Name = fields.Name.Value;
            tool.NameLower = Text.Lower(fields.Name.Value);
        }
        if (fields.Description.Presence == Presence.Null)
        {
            tool.Description = null;
            tool.DescriptionLower = null;
        }
        if (fields.Description.Ok)
        {
            tool.Description = fields.Description.Value;
            tool.DescriptionLower = Text.Lower(fields.Description.Value);
        }
        if (fields.Category.Ok) tool.Category = fields.Category.Value;
        if (fields.Tags.Ok) tool.Tags = fields.Tags.Value;
        if (fields.Condition.Ok) tool.Condition = fields.Condition.Value;
        if (fields.DailyFeeCents.Ok) tool.DailyFeeCents = fields.DailyFeeCents.Value;
        if (fields.DepositCents.Ok) tool.DepositCents = fields.DepositCents.Value;
    }

    /// <summary>TOOL-2 tags: at most 10 after de-duplication, each matching the tag pattern; stored sorted ordinally.</summary>
    private static Input<string[]> ReadTags(JsonBody body, Errors errors, string key)
    {
        if (body.Get("tags") is not { } element) return Input<string[]>.Absent;
        if (element.ValueKind == JsonValueKind.Null) return Input<string[]>.Null;
        if (element.ValueKind != JsonValueKind.Array)
            return Invalid<string[]>(errors, key, "must be an array of tags.");

        var tags = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !TagPattern().IsMatch(item.GetString()!))
                return Invalid<string[]>(errors, key, "each tag must match ^[a-z0-9-]{1,30}$.");
            tags.Add(item.GetString()!);
        }
        return tags.Count > MaxTags
            ? Invalid<string[]>(errors, key, "must contain at most 10 distinct tags.")
            : Input<string[]>.Of(tags.ToArray());
    }

    private static Input<T> Invalid<T>(Errors errors, string key, string message)
    {
        errors.Add(key, message);
        return Input<T>.Invalid;
    }
}
