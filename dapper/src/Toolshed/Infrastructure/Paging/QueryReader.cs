using System.Globalization;
using System.Text.RegularExpressions;
using Toolshed.Infrastructure.Json;

namespace Toolshed.Infrastructure.Paging;

/// <summary>
/// Typed readers for query parameters (GEN-16). Values arrive percent-decoded. Every error is keyed by the parameter
/// name. A parameter that is not repeatable and appears more than once, empty occurrences included, cannot be parsed
/// (GEN-7).
/// </summary>
public sealed partial class QueryReader(IQueryCollection query, ValidationErrors errors)
{
    /// <summary>A single value such as an ID filter: not repeatable, and empty is a value like any other (GEN-16).</summary>
    public Field<string> String(string name) => Single(name);

    /// <summary>
    /// A free-text parameter such as <c>q</c>: not repeatable, not trimmed, and empty means absent. Text that can't be
    /// stored or compared (U+0000, an unpaired surrogate) is invalid. ID filters (<see cref="String"/>) don't need this: an
    /// ID that can't exist simply matches nothing.
    /// </summary>
    public Field<string> Text(string name)
    {
        var value = NonEmpty(name);
        if (value.HasValue && !TextRules.IsStorable(value.Value!))
        {
            errors.Add(name, "contains a character that is not allowed");
            return new Field<string>(FieldState.Invalid);
        }
        return value;
    }

    /// <summary>A repeatable enum filter ("any of", GEN-13): every value must be allowed. Returns the distinct values in ordinal order.</summary>
    public Field<IReadOnlyList<string>> EnumSet(string name, IReadOnlyCollection<string> allowed)
    {
        if (!query.TryGetValue(name, out var values))
        {
            return new Field<IReadOnlyList<string>>(FieldState.Absent);
        }
        if (values.Any(value => !allowed.Contains(value!, StringComparer.Ordinal)))
        {
            errors.Add(name, $"must be one of: {string.Join(", ", allowed)}");
            return new Field<IReadOnlyList<string>>(FieldState.Invalid);
        }
        return new Field<IReadOnlyList<string>>(
            FieldState.Value, values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()!);
    }

    /// <summary>A single enum value (GEN-13), not repeatable.</summary>
    public Field<string> Enum(string name, IReadOnlyCollection<string> allowed)
    {
        var value = Single(name);
        if (value.HasValue && !allowed.Contains(value.Value!, StringComparer.Ordinal))
        {
            errors.Add(name, $"must be one of: {string.Join(", ", allowed)}");
            return new Field<string>(FieldState.Invalid);
        }
        return value;
    }

    /// <summary>
    /// A repeatable filter whose every value must satisfy <paramref name="isValid"/> (such as <c>tag</c>, TOOL-7). Returns the
    /// distinct values in ordinal order.
    /// </summary>
    public Field<IReadOnlyList<string>> PatternSet(string name, Func<string, bool> isValid)
    {
        if (!query.TryGetValue(name, out var values))
        {
            return new Field<IReadOnlyList<string>>(FieldState.Absent);
        }
        if (values.Any(value => !isValid(value ?? "")))
        {
            errors.Add(name, "has a value that is not valid");
            return new Field<IReadOnlyList<string>>(FieldState.Invalid);
        }
        return new Field<IReadOnlyList<string>>(
            FieldState.Value, values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()!);
    }

    /// <summary>GEN-12: <c>true</c> or <c>false</c>, not repeatable.</summary>
    public Field<bool> Boolean(string name)
    {
        var text = Single(name);
        return text switch
        {
            { HasValue: false } => new Field<bool>(text.State),
            { Value: "true" } => new Field<bool>(FieldState.Value, true),
            { Value: "false" } => new Field<bool>(FieldState.Value, false),
            _ => Invalid<bool>(name, "must be true or false"),
        };
    }

    /// <summary>GEN-4: a <c>YYYY-MM-DD</c> calendar date, not repeatable.</summary>
    public Field<DateOnly> Date(string name)
    {
        var text = Single(name);
        if (!text.HasValue)
        {
            return new Field<DateOnly>(text.State);
        }
        return Formats.TryParseDate(text.Value!, out var date)
            ? new Field<DateOnly>(FieldState.Value, date)
            : Invalid<DateOnly>(name, "must be a date in YYYY-MM-DD form");
    }

    private Field<T> Invalid<T>(string name, string message)
    {
        errors.Add(name, message);
        return new Field<T>(FieldState.Invalid);
    }

    /// <summary>GEN-11: an optional <c>-</c> and decimal digits, from <paramref name="min"/> to <paramref name="max"/>.</summary>
    public Field<long> Integer(string name, long min, long max)
    {
        var text = Single(name);
        if (!text.HasValue)
        {
            return new Field<long>(text.State);
        }
        if (!IntegerPattern().IsMatch(text.Value!))
        {
            errors.Add(name, "must be an integer");
            return new Field<long>(FieldState.Invalid);
        }
        // Digits too many for a long are outside every allowed range.
        if (!long.TryParse(text.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            || value < min || value > max)
        {
            errors.Add(name, $"must be from {min} to {max}");
            return new Field<long>(FieldState.Invalid);
        }
        return new Field<long>(FieldState.Value, value);
    }

    /// <summary>PAGE-1: <c>limit</c> (1–100, default 20) and <c>cursor</c> (empty means absent; decoded later, at GEN-8 step 8).</summary>
    public PageQuery Page()
    {
        var limit = Integer("limit", 1, 100);
        var cursor = NonEmpty("cursor"); // any other character makes it an invalid cursor, at step 8
        return new PageQuery(limit.HasValue ? (int)limit.Value : PageQuery.DefaultLimit, cursor.Value);
    }

    /// <summary>A single value where empty means absent.</summary>
    private Field<string> NonEmpty(string name)
    {
        var value = Single(name);
        return value is { HasValue: true, Value: "" } ? new Field<string>(FieldState.Absent) : value;
    }

    private Field<string> Single(string name)
    {
        if (!query.TryGetValue(name, out var values))
        {
            return new Field<string>(FieldState.Absent);
        }
        if (values.Count > 1)
        {
            errors.Add(name, "must not be repeated");
            return new Field<string>(FieldState.Invalid);
        }
        return new Field<string>(FieldState.Value, values[0] ?? "");
    }

    [GeneratedRegex(@"^-?[0-9]+\z")]
    private static partial Regex IntegerPattern();
}

public sealed record PageQuery(int Limit, string? Cursor)
{
    public const int DefaultLimit = 20;
}
