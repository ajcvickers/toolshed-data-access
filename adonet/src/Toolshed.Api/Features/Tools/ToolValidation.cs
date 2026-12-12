using System.Text.Json;
using System.Text.RegularExpressions;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

public static class Categories
{
    /// <summary>In ordinal order, which is also the utilization report's row order (REP-1).</summary>
    public static readonly string[] All = ["automotive", "cleaning", "garden", "hand-tools", "ladders", "other", "power-tools"];
}

public static class Conditions
{
    public const string Good = "good";
    public const string Broken = "broken";
    public static readonly string[] All = ["new", Good, "worn", Broken];
}

/// <summary>The writable properties of a tool, validated (TOOL-2).</summary>
public sealed record ToolInput(
    string AssetTag,
    string Name,
    string? Description,
    string Category,
    string[] Tags,
    string Condition,
    long DailyFeeCents,
    long DepositCents);

/// <summary>TOOL-2 rules, shared by create, patch (TOOL-4) and import (TOOL-6).</summary>
public static partial class ToolValidation
{
    public const long MaxDailyFeeCents = 100_000;
    public const long MaxDepositCents = 1_000_000;

    /// <summary>Validates a create or import item. Returns null when anything is invalid (errors are recorded).</summary>
    public static ToolInput? ValidateNew(BodyReader body)
    {
        var assetTag = AssetTag(body);
        var name = Name(body);
        var description = Description(body);
        var category = body.RequiredEnum("category", Categories.All);
        var tags = body.Raw("tags") is { ValueKind: not JsonValueKind.Null } ? Tags(body) : [];
        var condition = body.OptionalEnum("condition", Conditions.All) ?? Conditions.Good;
        var dailyFee = body.RequiredInteger("dailyFeeCents", 0, MaxDailyFeeCents);
        var deposit = body.RequiredInteger("depositCents", 0, MaxDepositCents);

        return assetTag is null || name is null || category is null || tags is null || dailyFee is null || deposit is null
               || body.Failed("description") || body.Failed("condition")
            ? null
            : new ToolInput(assetTag, name, description, category, tags, condition, dailyFee.Value, deposit.Value);
    }

    /// <summary>
    /// Applies a merge patch (TOOL-4) to <paramref name="current"/>. Absent properties are unchanged; null is an
    /// error except for description, where it removes the value.
    /// </summary>
    public static ToolInput ApplyPatch(BodyReader body, ToolInput current)
    {
        var description = body.PatchString("description");
        if (description is { Present: true, IsNull: false }) Description(body);

        return new ToolInput(
            body.Has("assetTag") ? AssetTag(body) ?? current.AssetTag : current.AssetTag,
            body.Has("name") ? Name(body) ?? current.Name : current.Name,
            description.Present ? description.Value : current.Description,
            body.Has("category") ? body.RequiredEnum("category", Categories.All) ?? current.Category : current.Category,
            body.Has("tags") ? Tags(body) ?? current.Tags : current.Tags,
            body.Has("condition") ? body.RequiredEnum("condition", Conditions.All) ?? current.Condition : current.Condition,
            body.Has("dailyFeeCents") ? body.RequiredInteger("dailyFeeCents", 0, MaxDailyFeeCents) ?? current.DailyFeeCents : current.DailyFeeCents,
            body.Has("depositCents") ? body.RequiredInteger("depositCents", 0, MaxDepositCents) ?? current.DepositCents : current.DepositCents);
    }

    /// <summary>Whether an asset tag matches the TOOL-2 pattern (import duplicate checks use only these).</summary>
    public static bool IsAssetTag(string value) => AssetTagPattern().IsMatch(value);

    /// <summary>Required, matches the pattern, stored upper-cased.</summary>
    private static string? AssetTag(BodyReader body)
    {
        var value = body.RequiredString("assetTag");
        if (value is null) return null;
        if (IsAssetTag(value)) return value.ToUpperInvariant();
        body.Error("assetTag", "Must match ^[A-Za-z]{2,4}-[0-9]{4,6}$.");
        return null;
    }

    /// <summary>Required, 1–100 code points after trimming, stored trimmed.</summary>
    private static string? Name(BodyReader body)
    {
        var value = body.RequiredString("name");
        if (value is null) return null;
        var trimmed = Text.Trim(value);
        if (Text.CodePoints(trimmed) is >= 1 and <= 100) return trimmed;
        body.Error("name", "Must be 1 to 100 characters after trimming.");
        return null;
    }

    /// <summary>Optional, at most 2000 code points, stored exactly as given.</summary>
    private static string? Description(BodyReader body)
    {
        var value = body.OptionalString("description");
        if (value is null || Text.CodePoints(value) <= 2000) return value;
        body.Error("description", "Must be at most 2000 characters.");
        return null;
    }

    /// <summary>An array of up to 10 distinct tags matching the pattern, de-duplicated and sorted ordinally.</summary>
    private static string[]? Tags(BodyReader body)
    {
        const string message = "Must be an array of at most 10 distinct tags matching ^[a-z0-9-]{1,30}$.";
        if (body.Raw("tags") is not { ValueKind: JsonValueKind.Array } array)
        {
            body.Error("tags", message);
            return null;
        }

        var tags = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !TagPattern().IsMatch(item.GetString()!))
            {
                body.Error("tags", message);
                return null;
            }

            tags.Add(item.GetString()!);
        }

        if (tags.Count <= 10) return [.. tags];
        body.Error("tags", message);
        return null;
    }

    public static bool IsTag(string value) => TagPattern().IsMatch(value);

    [GeneratedRegex(@"\A[A-Za-z]{2,4}-[0-9]{4,6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AssetTagPattern();

    [GeneratedRegex(@"\A[a-z0-9-]{1,30}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();
}
