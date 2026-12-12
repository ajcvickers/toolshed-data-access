using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolshed.Infrastructure;

/// <summary>GEN-4 wire formats for timestamps and calendar dates.</summary>
public static partial class Formats
{
    public static string Timestamp(DateTime utc) =>
        TruncateToSecond(utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Parses <c>YYYY-MM-DD</c>: exactly that pattern (ASCII digits, nothing before or after) and a real Gregorian date with
    /// a year from 0001 to 9999.
    /// </summary>
    public static bool TryParseDate(string text, out DateOnly date)
    {
        date = default;
        return DatePattern().IsMatch(text)
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    /// <summary>GEN-4: timestamps are the clock value truncated to the whole second.</summary>
    public static DateTime TruncateToSecond(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, value.Kind);

    // \z rather than $, which would also match before a trailing newline (GEN-10).
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z")]
    private static partial Regex DatePattern();
}
