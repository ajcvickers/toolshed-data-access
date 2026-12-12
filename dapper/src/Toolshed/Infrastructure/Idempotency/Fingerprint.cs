using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Toolshed.Infrastructure.Idempotency;

/// <summary>
/// IDEM-2: a request's fingerprint, the SHA-256 of its method, raw path and body. A JSON body is canonicalised first
/// (object properties sorted ordinally, no whitespace, numbers by value), so only the JSON value matters; any other body
/// is taken byte for byte.
/// </summary>
public static class Fingerprint
{
    private const byte RawBody = 0;
    private const byte JsonBody = 1;

    public static byte[] Compute(string method, string rawPath, ReadOnlySpan<byte> body)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(method));
        hash.AppendData([0]);
        hash.AppendData(Encoding.UTF8.GetBytes(rawPath));
        hash.AppendData([0]);
        if (TryCanonicalize(body) is { } canonical)
        {
            hash.AppendData([JsonBody]);
            hash.AppendData(canonical);
        }
        else
        {
            hash.AppendData([RawBody]);
            hash.AppendData(body);
        }
        return hash.GetHashAndReset();
    }

    private static byte[]? TryCanonicalize(ReadOnlySpan<byte> body)
    {
        JsonDocument document;
        try
        {
            var reader = new Utf8JsonReader(body, new JsonReaderOptions { MaxDepth = Toolshed.Infrastructure.Json.JsonBody.MaxDepth });
            if (!JsonDocument.TryParseValue(ref reader, out var parsed) || reader.Read())
            {
                return null; // empty, or something after the value
            }
            document = parsed;
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var buffer = new MemoryStream();
            try
            {
                using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = Toolshed.Infrastructure.Json.JsonBody.MaxDepth });
                Write(writer, document.RootElement);
            }
            catch (InvalidOperationException)
            {
                return null; // a string that is not valid Unicode (an escaped unpaired surrogate): compare the bytes
            }
            return buffer.ToArray();
        }
    }

    private static void Write(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    Write(writer, item);
                }
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                // By value: 300, 300.0 and 3e2 are the same number. Values beyond double's range keep their text.
                writer.WriteRawValue(
                    element.TryGetDouble(out var number) && double.IsFinite(number)
                        ? (number == 0 ? "0" : number.ToString("R", CultureInfo.InvariantCulture)) // -0 is 0
                        : element.GetRawText(),
                    skipInputValidation: true);
                break;
            default:
                element.WriteTo(writer); // strings, true, false, null
                break;
        }
    }
}
