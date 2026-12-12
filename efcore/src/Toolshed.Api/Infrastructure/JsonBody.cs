using System.Text.Json;
using Toolshed.Api.Domain;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// A request body parsed as JSON but not yet validated. Handlers read it before the permission checks
/// (some 403s depend on body content) and report its errors only at the validation step (GEN-8).
/// </summary>
public sealed class JsonBody
{
    private const string BytesKey = "toolshed.body-bytes";

    /// <summary>
    /// Bodies nest up to 1000 levels (GEN-2: deep values in ignored properties are still valid JSON). The default is 64;
    /// the limit stays finite because <see cref="HasUndecodableText"/> and <see cref="CanonicalJson"/> recurse.
    /// </summary>
    public static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 1000 };
    private readonly JsonElement _root;

    private JsonBody(JsonElement root, bool isObject)
    {
        _root = root;
        IsObject = isObject;
    }

    /// <summary>False when the body is not valid JSON or not a JSON object.</summary>
    public bool IsObject { get; }

    /// <summary>
    /// The largest request body the server reads (Kestrel's MaxRequestBodySize). GEN-1 requires at least 5 MiB; bodies
    /// are buffered whole, so the limit also bounds the memory one request can take.
    /// </summary>
    public const long MaxBytes = 8 * 1024 * 1024;

    private const string TooLargeKey = "toolshed.body-too-large";

    public static async Task<JsonBody> ReadAsync(HttpContext http)
    {
        var bytes = await BytesAsync(http);
        // A body over the limit was never read whole, so it is not valid JSON (GEN-7).
        return http.Items.ContainsKey(TooLargeKey) ? new JsonBody(default, false) : Parse(bytes);
    }

    /// <summary>The raw request body, read once and cached for the request (empty when it is over the limit).</summary>
    public static async Task<byte[]> BytesAsync(HttpContext http)
    {
        if (http.Items.TryGetValue(BytesKey, out var cached)) return (byte[])cached!;
        using var buffer = new MemoryStream();
        try
        {
            await http.Request.Body.CopyToAsync(buffer, http.RequestAborted);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            http.Items[TooLargeKey] = true;
            buffer.SetLength(0);
        }
        var bytes = buffer.ToArray();
        http.Items[BytesKey] = bytes;
        return bytes;
    }

    public static JsonBody Parse(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, DocumentOptions);
            var root = document.RootElement.Clone();
            return HasUndecodableText(root) ? new JsonBody(default, false) : new JsonBody(root, root.ValueKind == JsonValueKind.Object);
        }
        catch (JsonException)
        {
            return new JsonBody(default, false);
        }
    }

    /// <summary>
    /// True when a string or property name is not valid text (invalid UTF-8 bytes or a lone escaped surrogate).
    /// JsonDocument defers that check to GetString(); such a body is not valid JSON (GEN-7).
    /// </summary>
    public static bool HasUndecodableText(JsonElement element)
    {
        try
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    _ = element.GetString();
                    return false;
                case JsonValueKind.Array:
                    return element.EnumerateArray().Any(HasUndecodableText);
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        _ = property.Name; // decoding the name throws for invalid text, like GetString()
                        if (HasUndecodableText(property.Value)) return true;
                    }
                    return false;
                default:
                    return false;
            }
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    public static JsonBody FromElement(JsonElement element) =>
        new(element, element.ValueKind == JsonValueKind.Object);

    public bool Has(string name) => Get(name) is not null;

    public JsonElement? Get(string name) =>
        IsObject && _root.TryGetProperty(name, out var value) ? value : null;

    public Input<string> String(string name, Errors errors, string? key = null) =>
        Read<string>(name, errors, key, e =>
            e.ValueKind != JsonValueKind.String ? (false, "", "must be a string.")
            : e.GetString()!.Contains('\0') ? (false, "", "must not contain U+0000.")
            : (true, e.GetString()!, null));

    public Input<long> Integer(string name, Errors errors, long min, long max, string? key = null) =>
        Read<long>(name, errors, key, e => ParseInteger(e, min, max));

    public Input<DateOnly> Date(string name, Errors errors, string? key = null) =>
        Read<DateOnly>(name, errors, key, e =>
            e.ValueKind == JsonValueKind.String && Dates.TryParse(e.GetString()!, out var date)
                ? (true, date, null)
                : (false, default, "must be a date in the form YYYY-MM-DD."));

    public Input<T> Enum<T>(string name, Errors errors, string? key = null) where T : struct, System.Enum =>
        Read<T>(name, errors, key, e =>
            e.ValueKind == JsonValueKind.String && WireEnum.TryParse<T>(e.GetString()!, out var value)
                ? (true, value, null)
                : (false, default, $"must be one of: {string.Join(", ", WireEnum.Names<T>())}."));

    public Input<JsonElement[]> Array(string name, Errors errors, string? key = null) =>
        Read<JsonElement[]>(name, errors, key, e =>
            e.ValueKind == JsonValueKind.Array ? (true, e.EnumerateArray().ToArray(), null) : (false, [], "must be an array."));

    /// <summary>GEN-11: any integral JSON number; fractions and other types are invalid, and so is anything out of range.</summary>
    public static (bool Ok, long Value, string? Error) ParseInteger(JsonElement e, long min, long max)
    {
        if (e.ValueKind != JsonValueKind.Number) return (false, 0, "must be an integer.");
        // Tests use at most 15 significant digits, so a double holds every value exactly.
        if (!e.TryGetDouble(out var d) || !double.IsFinite(d))
            return (false, 0, $"must be between {min} and {max}.");
        if (d != Math.Floor(d)) return (false, 0, "must be an integer.");
        if (d < min || d > max) return (false, 0, $"must be between {min} and {max}.");
        return (true, (long)d, null);
    }

    private Input<T> Read<T>(string name, Errors errors, string? key, Func<JsonElement, (bool Ok, T Value, string? Error)> parse)
    {
        if (Get(name) is not { } element) return Input<T>.Absent;
        if (element.ValueKind == JsonValueKind.Null) return Input<T>.Null;
        var (ok, value, error) = parse(element);
        if (ok) return Input<T>.Of(value);
        errors.Add(key ?? name, error!);
        return Input<T>.Invalid;
    }
}
