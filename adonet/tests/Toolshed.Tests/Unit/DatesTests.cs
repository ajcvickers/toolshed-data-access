using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Unit;

public class DatesTests
{
    [Theory]
    [InlineData("2024-02-29", true)]
    [InlineData("2023-02-29", false)]
    [InlineData("0001-01-01", true)]
    [InlineData("9999-12-31", true)]
    [InlineData("0000-01-01", false)]
    [InlineData("2026-1-01", false)]
    [InlineData("2026-01-01\n", false)]
    [InlineData(" 2026-01-01", false)]
    [InlineData("2026-13-01", false)]
    [InlineData("2026-01-01T00:00:00Z", false)]
    [InlineData("９９９９-01-01", false)]
    [InlineData("", false)]
    public void GEN4_date_parsing(string text, bool ok)
    {
        Assert.Equal(ok, Dates.TryParse(text, out var date));
        if (ok) Assert.Equal(text, date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }
}
