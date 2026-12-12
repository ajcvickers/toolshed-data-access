using System.Text.Json;

namespace Toolshed.Api.Infrastructure;

/// <summary>A PATCH property: absent, explicitly null, or a value (JSON Merge Patch, RFC 7396).</summary>
public readonly record struct Patch<T>(bool Present, bool IsNull, T? Value);

/// <summary>
/// Reads and validates properties of a JSON object body, recording at most one error per key (GEN-7). Each
/// method returns null when the value is absent or invalid; callers check <see cref="Failed"/> before using a
/// value in a rule that compares inputs.
/// </summary>
public sealed class BodyReader(JsonElement obj, ValidationErrors errors, string keyPrefix = "")
{
    public bool Has(string name) => obj.TryGetProperty(name, out _);

    public bool Failed(string name) => errors.Has(Key(name));

    public void Error(string name, string message)
    {
        if (!Failed(name)) errors.Add(Key(name), message);
    }

    public JsonElement? Raw(string name) => obj.TryGetProperty(name, out var value) ? value : null;

    public string? RequiredString(string name) => Present(name, out var value) ? AsString(name, value) : null;

    public string? OptionalString(string name) =>
        Raw(name) is { ValueKind: not JsonValueKind.Null } value ? AsString(name, value) : null;

    public Patch<string> PatchString(string name) => Raw(name) switch
    {
        null => new Patch<string>(false, false, null),
        { ValueKind: JsonValueKind.Null } => new Patch<string>(true, true, null),
        var value => new Patch<string>(true, false, AsString(name, value.Value)),
    };

    public long? RequiredInteger(string name, long min, long max) =>
        Present(name, out var value) ? AsInteger(name, value, min, max) : null;

    public long? OptionalInteger(string name, long min, long max) =>
        Raw(name) is { ValueKind: not JsonValueKind.Null } value ? AsInteger(name, value, min, max) : null;

    public DateOnly? RequiredDate(string name)
    {
        var text = RequiredString(name);
        if (text is null) return null;
        if (Dates.TryParse(text, out var date)) return date;
        Error(name, "Must be a date in YYYY-MM-DD format.");
        return null;
    }

    public string? RequiredEnum(string name, IReadOnlyCollection<string> allowed) =>
        Present(name, out var value) ? AsEnum(name, value, allowed) : null;

    public string? OptionalEnum(string name, IReadOnlyCollection<string> allowed) =>
        Raw(name) is { ValueKind: not JsonValueKind.Null } value ? AsEnum(name, value, allowed) : null;

    private string Key(string name) => keyPrefix + name;

    private bool Present(string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null) return true;
        Error(name, "Is required.");
        return false;
    }

    private string? AsString(string name, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        Error(name, "Must be a string.");
        return null;
    }

    private long? AsInteger(string name, JsonElement value, long min, long max)
    {
        if (value.ValueKind != JsonValueKind.Number)
        {
            Error(name, "Must be an integer.");
            return null;
        }

        switch (JsonNumber.ParseInteger(value.GetRawText(), out var number))
        {
            case IntegerParse.NotInteger:
                Error(name, "Must be an integer.");
                return null;
            case IntegerParse.Ok when number >= min && number <= max:
                return number;
            default:
                Error(name, $"Must be between {min} and {max}.");
                return null;
        }
    }

    private string? AsEnum(string name, JsonElement value, IReadOnlyCollection<string> allowed)
    {
        var text = AsString(name, value);
        if (text is null) return null;
        if (allowed.Contains(text)) return text;
        Error(name, "Must be one of: " + string.Join(", ", allowed) + ".");
        return null;
    }
}
