using System.Text.Json;

namespace Toolshed.Infrastructure.Json;

/// <summary>
/// Typed readers for the properties of a JSON request body. Each reader records any type or parse error under
/// <c>keyPrefix + name</c> and reports it as <see cref="FieldState.Invalid"/>. A required property that is absent or
/// <c>null</c> is recorded as missing (GEN-2). An optional property read with <c>nullable: false</c> (a PATCH property
/// that cannot be cleared) records a present <c>null</c> as invalid. Range and cross-field rules are left to the caller,
/// who applies them only to fields that have a value.
/// </summary>
public sealed class BodyReader(JsonElement body, ValidationErrors errors, string keyPrefix = "")
{
    /// <summary>GEN-11: the largest integer accepted for an input with no stated maximum (2^53 − 1).</summary>
    public const long MaxSafeInteger = 9_007_199_254_740_991;

    public Field<string> String(string name, bool required, bool nullable = true) =>
        Read(name, required, nullable, element => element.ValueKind != JsonValueKind.String
            ? Invalid<string>(name, "must be a string")
            : JsonBody.TryGetStorableString(element, out var value)
                ? new Field<string>(FieldState.Value, value)
                : Invalid<string>(name, NotStorable));

    /// <summary>GEN-11: any JSON number with an integral value, from <paramref name="min"/> to <paramref name="max"/>.</summary>
    public Field<long> Integer(string name, bool required, long min, long max, bool nullable = true) =>
        Read(name, required, nullable, element =>
        {
            if (element.ValueKind != JsonValueKind.Number)
            {
                return Invalid<long>(name, "must be an integer");
            }
            // Numbers beyond decimal's range (about 7.9e28) are integral and outside every allowed range.
            if (!element.TryGetDecimal(out var value))
            {
                return Invalid<long>(name, $"must be from {min} to {max}");
            }
            // decimal rounds magnitudes below 1e-28 to 0, so a double check catches tiny fractions such as 1e-300.
            if (value != decimal.Truncate(value) || (element.TryGetDouble(out var approximate) && approximate != Math.Floor(approximate)))
            {
                return Invalid<long>(name, "must be an integer");
            }
            if (value < min || value > max)
            {
                return Invalid<long>(name, $"must be from {min} to {max}");
            }
            return new Field<long>(FieldState.Value, (long)value);
        });

    public Field<DateOnly> Date(string name, bool required, bool nullable = true) =>
        Read(name, required, nullable, element =>
            element.ValueKind == JsonValueKind.String && JsonBody.TryGetStorableString(element, out var text) && Formats.TryParseDate(text, out var date)
                ? new Field<DateOnly>(FieldState.Value, date)
                : Invalid<DateOnly>(name, "must be a date in YYYY-MM-DD form"));

    /// <summary>GEN-13: one of <paramref name="allowed"/>, compared case-sensitively.</summary>
    public Field<string> Enum(string name, bool required, IReadOnlyCollection<string> allowed, bool nullable = true) =>
        Read(name, required, nullable, element =>
            element.ValueKind == JsonValueKind.String && JsonBody.TryGetStorableString(element, out var text) && allowed.Contains(text, StringComparer.Ordinal)
                ? new Field<string>(FieldState.Value, text)
                : Invalid<string>(name, $"must be one of: {string.Join(", ", allowed)}"));

    /// <summary>An array of strings. Any problem, including a non-string element, is keyed by the array's name.</summary>
    public Field<IReadOnlyList<string>> StringArray(string name, bool required, bool nullable = true) =>
        Read(name, required, nullable, element =>
        {
            if (element.ValueKind != JsonValueKind.Array
                || element.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            {
                return Invalid<IReadOnlyList<string>>(name, "must be an array of strings");
            }
            var items = new List<string>();
            foreach (var item in element.EnumerateArray())
            {
                if (!JsonBody.TryGetStorableString(item, out var text))
                {
                    return Invalid<IReadOnlyList<string>>(name, NotStorable);
                }
                items.Add(text);
            }
            return new Field<IReadOnlyList<string>>(FieldState.Value, items);
        });

    /// <summary>The raw JSON value, for rules that depend on the value whatever its type.</summary>
    public Field<JsonElement> Raw(string name) =>
        Read(name, required: false, nullable: true, element => new Field<JsonElement>(FieldState.Value, element));

    /// <summary>Records that a parsed value breaks a rule (a length, pattern or range) and returns it as invalid.</summary>
    public Field<T> Reject<T>(string name, string message) => Invalid<T>(name, message);

    private const string NotStorable = "contains a character that is not allowed";

    private Field<T> Read<T>(string name, bool required, bool nullable, Func<JsonElement, Field<T>> parse)
    {
        if (!body.TryGetProperty(name, out var element))
        {
            return Missing<T>(name, required, FieldState.Absent);
        }
        if (element.ValueKind == JsonValueKind.Null)
        {
            return required || nullable ? Missing<T>(name, required, FieldState.Null) : Invalid<T>(name, "must not be null");
        }
        return parse(element);
    }

    private Field<T> Missing<T>(string name, bool required, FieldState state)
    {
        if (required)
        {
            errors.Add(keyPrefix + name, "is required");
        }
        return new Field<T>(state);
    }

    private Field<T> Invalid<T>(string name, string message)
    {
        errors.Add(keyPrefix + name, message);
        return new Field<T>(FieldState.Invalid);
    }
}
