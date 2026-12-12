using System.Globalization;
using System.Text.RegularExpressions;

namespace Toolshed.Api.Infrastructure;

/// <summary>Calendar dates (GEN-4).</summary>
public static partial class Dates
{
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z")]
    private static partial Regex Shape();

    public static bool TryParse(string text, out DateOnly date)
    {
        date = default;
        return Shape().IsMatch(text)
               && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    public static int DaysBetween(DateOnly from, DateOnly to) => to.DayNumber - from.DayNumber;

    /// <summary>00:00:00Z on the date.</summary>
    public static DateTimeOffset StartOfDay(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
