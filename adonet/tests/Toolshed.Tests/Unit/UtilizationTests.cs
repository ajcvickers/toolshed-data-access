using Toolshed.Api.Features.Reports;

namespace Toolshed.Tests.Unit;

public class UtilizationTests
{
    [Theory]
    [InlineData(11, 4, 28, "0.0982")]
    [InlineData(1, 3, 1, "0.3333")]
    [InlineData(2, 3, 1, "0.6667")]
    [InlineData(1, 8, 25000, "0")]        // 0.000005 rounds down
    [InlineData(1, 20000, 1, "0.0001")]   // exactly 0.00005 rounds half away from zero
    [InlineData(1, 16, 1, "0.0625")]
    [InlineData(5, 5, 1, "1")]
    [InlineData(0, 0, 5, "0")]
    [InlineData(3, 0, 5, "0")]
    [InlineData(7, 1, 2, "3.5")]          // REP-1 / v0.9 C-9: not capped at 1
    public void REP1_utilization_is_exact_and_rounded_half_away_from_zero(long loanDays, long toolCount, int days, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Utilization.Ratio(loanDays, toolCount, days));

    [Fact]
    public void REP1_utilization_serializes_without_exponent() =>
        Assert.Equal("0.0982", System.Text.Json.JsonSerializer.Serialize(Utilization.Ratio(11, 4, 28)));
}
