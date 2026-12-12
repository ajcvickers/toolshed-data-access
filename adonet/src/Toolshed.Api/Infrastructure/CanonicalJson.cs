using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Request fingerprints for idempotency (IDEM-2): method, path and the body as a JSON value, ignoring property
/// order and whitespace and comparing numbers by value. A body that is not valid JSON is compared by its bytes.
/// </summary>
public static class CanonicalJson
{
    public static string Fingerprint(string method, string path, RequestBody body)
    {
        var builder = new StringBuilder().Append(method).Append('\n').Append(path).Append('\n');
        if (body.Root is { } root)
            Write(builder.Append("json:"), root);
        else
            builder.Append("raw:").Append(Convert.ToBase64String(body.Raw));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static void Write(StringBuilder builder, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                builder.Append('{');
                var first = true;
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!first) builder.Append(',');
                    first = false;
                    builder.Append(JsonSerializer.Serialize(property.Name)).Append(':');
                    Write(builder, property.Value);
                }

                builder.Append('}');
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (index++ > 0) builder.Append(',');
                    Write(builder, item);
                }

                builder.Append(']');
                break;
            case JsonValueKind.String:
                builder.Append(JsonSerializer.Serialize(element.GetString()));
                break;
            case JsonValueKind.Number:
                builder.Append(JsonNumber.Canonical(element.GetRawText()));
                break;
            default: // true, false, null
                builder.Append(element.GetRawText());
                break;
        }
    }
}
