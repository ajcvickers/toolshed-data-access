using System.Text.Json;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Infrastructure.Json;

public static class JsonBody
{
    private static readonly IReadOnlyDictionary<string, string[]> NoErrorKeys = new Dictionary<string, string[]>();

    /// <summary>
    /// Valid JSON is accepted at any reasonable depth (the parser's default of 64 would reject valid bodies, GEN-2). Shared
    /// with the idempotency fingerprint, so both read the same bodies.
    /// </summary>
    public const int MaxDepth = 1000;

    public static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = MaxDepth };

    /// <summary>
    /// The value of a JSON string, if it is storable text (<see cref="TextRules.IsStorable"/>). Use this, never
    /// <see cref="JsonElement.GetString"/>, on request values: a JSON escape of an unpaired surrogate parses, but
    /// <c>GetString</c> throws for it.
    /// </summary>
    public static bool TryGetStorableString(JsonElement element, out string value)
    {
        value = "";
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }
        try
        {
            value = element.GetString()!;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        return TextRules.IsStorable(value);
    }

    /// <summary>
    /// Reads the request body as a JSON object. An empty body, invalid JSON, or any other JSON value gives 400
    /// <c>validation</c> with an empty <c>errors</c> object (GEN-1, GEN-7).
    /// </summary>
    public static async Task<JsonElement> ReadObjectAsync(HttpRequest request, CancellationToken cancellationToken) =>
        await TryReadObjectAsync(request, cancellationToken) ?? throw NotAnObject();

    /// <summary>
    /// Reads the request body as a JSON object, or returns <c>null</c> when it is not one. For handlers that must look at
    /// the body before validation (GEN-8 step 4) but report a bad body only at the validation step, with
    /// <see cref="NotAnObject"/>.
    /// </summary>
    public static async Task<JsonElement?> TryReadObjectAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, cancellationToken);

        var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        // JsonDocument only notices malformed UTF-8 inside strings when they are read, which would surface as a 500.
        if (!System.Text.Unicode.Utf8.IsValid(bytes.Span))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes, DocumentOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            // A property name with an unpaired surrogate parses, but every later lookup by name throws: refuse it here.
            return document.RootElement.ValueKind == JsonValueKind.Object && HasStorableNames(document.RootElement)
                ? document.RootElement.Clone()
                : null;
        }
    }

    /// <summary>Whether every property name in <paramref name="element"/>, at any depth, is storable text.</summary>
    private static bool HasStorableNames(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    string name;
                    try
                    {
                        name = property.Name;
                    }
                    catch (InvalidOperationException)
                    {
                        return false;
                    }
                    if (!TextRules.IsStorable(name) || !HasStorableNames(property.Value))
                    {
                        return false;
                    }
                }
                return true;
            case JsonValueKind.Array:
                return element.EnumerateArray().All(HasStorableNames);
            default:
                return true;
        }
    }

    /// <summary>The 400 for a body that is not a JSON object; its <c>errors</c> object is empty (GEN-7).</summary>
    public static ApiException NotAnObject() => Problem.Validation(NoErrorKeys);
}
