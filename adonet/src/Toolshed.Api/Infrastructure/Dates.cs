using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolshed.Api.Infrastructure;

/// <summary>Calendar date input (GEN-4): exactly <c>YYYY-MM-DD</c>, a real Gregorian date, years 0001–9999.</summary>
public static partial class Dates
{
    public static bool TryParse(string text, out DateOnly date)
    {
        date = default;
        return DatePattern().IsMatch(text)
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    public static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Days from <paramref name="from"/> to <paramref name="to"/> (<c>to - from</c>).</summary>
    public static int DaysBetween(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber;

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();
}
