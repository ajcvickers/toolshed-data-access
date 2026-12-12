namespace Toolshed.Infrastructure;

/// <summary>GEN-10 string rules.</summary>
public static class TextRules
{
    /// <summary>The Unicode simple lower-case mapping, independent of culture, for case-insensitive comparison.</summary>
    public static string Lower(string value) => value.ToLowerInvariant();

    /// <summary>
    /// Removes leading and trailing characters with the Unicode <c>White_Space</c> property, which is exactly the set
    /// <see cref="char.IsWhiteSpace(char)"/> recognizes.
    /// </summary>
    public static string Trim(string value) => value.Trim();

    /// <summary>
    /// Whether <paramref name="value"/> can be stored and compared: valid Unicode (no unpaired surrogate) without U+0000,
    /// which PostgreSQL text cannot hold. Inputs that fail this are client errors, never 500s.
    /// </summary>
    public static bool IsStorable(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\0')
            {
                return false;
            }
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(value[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The length in Unicode code points.</summary>
    public static int Length(string value) => value.EnumerateRunes().Count();
}
