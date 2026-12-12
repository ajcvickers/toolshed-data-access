namespace Toolshed.Api.Infrastructure;

public enum IntegerParse
{
    Ok,
    NotInteger,
    OutOfRange,
}

/// <summary>
/// Exact handling of JSON number literals (GEN-11, IDEM-2). Works on the literal text, so that values such as
/// <c>1e-30</c> or <c>1e299</c> are classified exactly rather than through binary or decimal rounding.
/// </summary>
public static class JsonNumber
{
    /// <summary>Largest magnitude accepted for any integer input: 2^53 − 1 (GEN-5, GEN-11).</summary>
    public const long MaxSafeInteger = 9007199254740991;

    public static IntegerParse ParseInteger(string rawText, out long value)
    {
        value = 0;
        var (negative, digits, exponent) = Decompose(rawText);
        if (digits.Length == 0) return IntegerParse.Ok; // zero, whatever the sign or exponent
        if (exponent < 0) return IntegerParse.NotInteger;
        if (digits.Length + exponent > 16) return IntegerParse.OutOfRange;

        var magnitude = long.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
        for (var i = 0; i < exponent; i++) magnitude *= 10;
        if (magnitude > MaxSafeInteger) return IntegerParse.OutOfRange;

        value = negative ? -magnitude : magnitude;
        return IntegerParse.Ok;
    }

    /// <summary>A canonical text form: equal for literals with the same value (<c>300</c>, <c>3e2</c>, <c>300.0</c>).</summary>
    public static string Canonical(string rawText)
    {
        var (negative, digits, exponent) = Decompose(rawText);
        if (digits.Length == 0) return "0";
        return (negative ? "-" : "") + digits + "e" + exponent.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Splits a JSON number literal into sign, significant digits (no leading or trailing zeros) and a base-10
    /// exponent, so that value = digits × 10^exponent. Zero has no digits. Huge exponents saturate.
    /// </summary>
    private static (bool Negative, string Digits, long Exponent) Decompose(string text)
    {
        var negative = text.StartsWith('-');
        var body = negative ? text[1..] : text;

        long exponent = 0;
        var e = body.IndexOfAny(['e', 'E']);
        if (e >= 0)
        {
            var expText = body[(e + 1)..];
            exponent = long.TryParse(expText, System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : expText.StartsWith('-') ? long.MinValue / 4 : long.MaxValue / 4;
            body = body[..e];
        }

        var dot = body.IndexOf('.');
        var digits = dot >= 0 ? body[..dot] + body[(dot + 1)..] : body;
        if (dot >= 0) exponent -= body.Length - dot - 1;

        digits = digits.TrimStart('0');
        var trimmed = digits.TrimEnd('0');
        exponent += digits.Length - trimmed.Length;
        return (negative, trimmed, exponent);
    }
}
