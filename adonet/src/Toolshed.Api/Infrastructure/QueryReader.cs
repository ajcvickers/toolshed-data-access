using System.Text.RegularExpressions;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Reads and validates query parameters (GEN-11, GEN-12, GEN-13, GEN-16). Non-repeatable parameters that appear
/// more than once are keyed as unparseable; each method returns null when absent or invalid.
/// </summary>
public sealed partial class QueryReader(IQueryCollection query, ValidationErrors errors)
{
    public bool Failed(string name) => errors.Has(name);

    public void Error(string name, string message)
    {
        if (!Failed(name)) errors.Add(name, message);
    }

    public IReadOnlyList<string> Repeatable(string name) =>
        query.TryGetValue(name, out var values) ? values.Select(v => v ?? "").ToArray() : [];

    /// <summary>The single value of a non-repeatable parameter (possibly empty), or null when absent or repeated.</summary>
    public string? Single(string name)
    {
        if (!query.TryGetValue(name, out var values) || values.Count == 0) return null;
        if (values.Count == 1) return values[0] ?? "";
        Error(name, "Must not be repeated.");
        return null;
    }

    /// <summary>A text parameter where an empty value means absent (<c>q</c>).</summary>
    public string? Text(string name) => Single(name) is { Length: > 0 } value ? value : null;

    public string? Cursor() => Text("cursor");

    public int Limit() => (int)(Integer("limit", 1, 100) ?? 20);

    public DateOnly? Date(string name)
    {
        var text = Single(name);
        if (text is null) return null;
        if (Dates.TryParse(text, out var date)) return date;
        Error(name, "Must be a date in YYYY-MM-DD format.");
        return null;
    }

    public long? Integer(string name, long min, long max)
    {
        var text = Single(name);
        if (text is null) return null;
        if (IntegerPattern().IsMatch(text)
            && long.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out var value)
            && value >= min && value <= max)
            return value;
        Error(name, $"Must be an integer between {min} and {max}.");
        return null;
    }

    public bool? Boolean(string name)
    {
        switch (Single(name))
        {
            case null: return null;
            case "true": return true;
            case "false": return false;
            default:
                Error(name, "Must be true or false.");
                return null;
        }
    }

    public string? Enum(string name, IReadOnlyCollection<string> allowed)
    {
        var text = Single(name);
        if (text is null || allowed.Contains(text)) return text;
        Error(name, "Must be one of: " + string.Join(", ", allowed) + ".");
        return null;
    }

    public IReadOnlyList<string> RepeatableEnum(string name, IReadOnlyCollection<string> allowed)
    {
        var values = Repeatable(name);
        if (values.All(allowed.Contains)) return values;
        Error(name, "Each value must be one of: " + string.Join(", ", allowed) + ".");
        return [];
    }

    [GeneratedRegex(@"\A-?[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex IntegerPattern();
}
