using System.Text.RegularExpressions;

namespace Toolshed.Api.Infrastructure;

/// <summary>Reads query parameters with the rules of GEN-11, GEN-12, GEN-13 and GEN-16.</summary>
public sealed partial class QueryReader(IQueryCollection query, Errors errors)
{
    [GeneratedRegex(@"^-?[0-9]+\z")]
    private static partial Regex IntegerShape();

    public Errors Errors => errors;

    /// <summary>A non-repeatable parameter. Appearing more than once is an error keyed by its name.</summary>
    public Input<string> Single(string name, bool emptyIsAbsent = false)
    {
        var values = query[name];
        if (values.Count == 0) return Input<string>.Absent;
        if (values.Count > 1)
        {
            errors.Add(name, "must not be repeated.");
            return Input<string>.Invalid;
        }
        var value = values[0] ?? "";
        if (value.Contains('\0'))
        {
            errors.Add(name, "must not contain U+0000.");
            return Input<string>.Invalid;
        }
        return emptyIsAbsent && value.Length == 0 ? Input<string>.Absent : Input<string>.Of(value);
    }

    /// <summary>Every occurrence of a repeatable parameter.</summary>
    public IReadOnlyList<string> Many(string name) => query[name].Select(v => v ?? "").ToArray();

    public Input<long> Integer(string name, long min, long max) =>
        Parse<long>(name, text =>
            !IntegerShape().IsMatch(text) ? (false, 0L, "must be an integer.")
            : long.TryParse(text, out var n) && n >= min && n <= max ? (true, n, null)
            : (false, 0L, $"must be between {min} and {max}."));

    public Input<bool> Boolean(string name) =>
        Parse<bool>(name, text => text switch
        {
            "true" => (true, true, null),
            "false" => (true, false, null),
            _ => (false, false, "must be true or false."),
        });

    public Input<DateOnly> Date(string name) =>
        Parse<DateOnly>(name, text => Dates.TryParse(text, out var d) ? (true, d, null) : (false, default, "must be a date in the form YYYY-MM-DD."));

    public Input<T> Enum<T>(string name) where T : struct, System.Enum =>
        Parse<T>(name, text => WireEnum.TryParse<T>(text, out var v) ? (true, v, null) : (false, default, EnumMessage<T>()));

    /// <summary>A repeatable enum filter; any invalid occurrence is an error keyed by the name.</summary>
    public IReadOnlyList<T> EnumSet<T>(string name) where T : struct, System.Enum
    {
        var result = new List<T>();
        foreach (var text in Many(name))
        {
            if (WireEnum.TryParse<T>(text, out var value)) result.Add(value);
            else if (!errors.Has(name)) errors.Add(name, EnumMessage<T>());
        }
        return result;
    }

    private static string EnumMessage<T>() where T : struct, System.Enum =>
        $"must be one of: {string.Join(", ", WireEnum.Names<T>())}.";

    private Input<T> Parse<T>(string name, Func<string, (bool Ok, T Value, string? Error)> parse)
    {
        var raw = Single(name);
        if (!raw.Ok) return raw.Presence == Presence.Absent ? Input<T>.Absent : Input<T>.Invalid;
        var (ok, value, error) = parse(raw.Value);
        if (ok) return Input<T>.Of(value);
        errors.Add(name, error!);
        return Input<T>.Invalid;
    }
}
