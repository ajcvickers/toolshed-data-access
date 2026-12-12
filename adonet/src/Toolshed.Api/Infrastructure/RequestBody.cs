using System.Text;
using System.Text.Json;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// A request body read once, up front, without throwing: handlers inspect it for role checks (GEN-8 step 4)
/// before validating it (step 7).
/// </summary>
public sealed class RequestBody
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private RequestBody(byte[] raw, JsonElement? root)
    {
        Raw = raw;
        Root = root;
    }

    public byte[] Raw { get; }

    /// <summary>The parsed JSON value, or null when the body is not valid JSON (including an empty body).</summary>
    public JsonElement? Root { get; }

    public bool IsObject => Root is { ValueKind: JsonValueKind.Object };

    public static async Task<RequestBody> ReadAsync(HttpRequest request)
    {
        using var buffer = new MemoryStream();
        await request.Body.CopyToAsync(buffer, request.HttpContext.RequestAborted);
        var raw = buffer.ToArray();

        return new RequestBody(raw, Parse(raw));
    }

    /// <summary>
    /// Parses JSON, which must be UTF-8 (RFC 8259). JsonDocument does not check the bytes inside strings until a value
    /// is read, so invalid UTF-8 is rejected here first; otherwise it would surface later as a 500.
    /// </summary>
    private static JsonElement? Parse(byte[] raw)
    {
        try
        {
            StrictUtf8.GetCharCount(raw);
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.Clone();
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Gets a property when the body is an object that has it (null values included).</summary>
    public bool TryGet(string name, out JsonElement value)
    {
        value = default;
        return IsObject && Root!.Value.TryGetProperty(name, out value);
    }

    /// <summary>
    /// A reader over the body for validation. A body that is not a JSON object is a 400 on its own (GEN-7), so
    /// this throws as soon as that is known.
    /// </summary>
    public BodyReader Reader(ValidationErrors errors)
    {
        if (!IsObject) throw Problems.Validation(errors);
        return new BodyReader(Root!.Value, errors);
    }
}
