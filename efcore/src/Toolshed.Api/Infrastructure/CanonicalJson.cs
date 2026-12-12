using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// A canonical text form of a JSON value for idempotency fingerprints (IDEM-2): object properties sorted,
/// no whitespace, strings re-encoded, and numbers compared by exact value (300 = 300.0 = 3e2).
/// </summary>
public static class CanonicalJson
{
    public static string Write(JsonElement element)
    {
        var builder = new StringBuilder();
        Append(builder, element);
        return builder.ToString();
    }

    private static void Append(StringBuilder builder, JsonElement element)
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
                    Append(builder, property.Value);
                }
                builder.Append('}');
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (index++ > 0) builder.Append(',');
                    Append(builder, item);
                }
                builder.Append(']');
                break;
            case JsonValueKind.String:
                builder.Append(JsonSerializer.Serialize(element.GetString()));
                break;
            case JsonValueKind.Number:
                builder.Append(Number(element.GetRawText()));
                break;
            default:
                builder.Append(element.GetRawText()); // true, false, null
                break;
        }
    }

    /// <summary>
    /// Normalizes a JSON number literal exactly, as sign, significant digits and exponent:
    /// "300", "300.0" and "3.00E+2" all become "3e2"; zero (including "-0") becomes "0".
    /// </summary>
    public static string Number(string literal)
    {
        var negative = literal.StartsWith('-');
        var unsigned = negative ? literal[1..] : literal;
        var exponentAt = unsigned.IndexOfAny(['e', 'E']);
        var mantissa = exponentAt < 0 ? unsigned : unsigned[..exponentAt];
        var exponent = exponentAt < 0 ? 0 : long.Parse(unsigned[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

        var point = mantissa.IndexOf('.');
        var integerPart = point < 0 ? mantissa : mantissa[..point];
        var fractionPart = point < 0 ? "" : mantissa[(point + 1)..];
        var digits = (integerPart + fractionPart).TrimStart('0');
        exponent -= fractionPart.Length;
        if (digits.Length == 0) return "0";

        var significant = digits.TrimEnd('0');
        exponent += digits.Length - significant.Length;
        return (negative ? "-" : "") + significant + "e" + exponent.ToString(CultureInfo.InvariantCulture);
    }
}
