using Toolshed.Api.Domain;

namespace Toolshed.Tests.Infrastructure;

public class RoundingTests
{
    [Theory]
    [InlineData(1, 3, "0.3333")]
    [InlineData(2, 3, "0.6667")]
    [InlineData(1, 8, "0.125")]
    [InlineData(5, 100000, "0.0001")]   // 0.00005 rounds half away from zero
    [InlineData(4, 100000, "0")]
    [InlineData(0, 0, "0")]
    [InlineData(7, 0, "0")]
    [InlineData(3, 2, "1.5")]
    [InlineData(123456789, 7, "17636684.1429")]
    public void Ratio4_rounds_half_away_from_zero(long numerator, long denominator, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Rounding.Ratio4(numerator, denominator));

    [Fact]
    public void Ratio4_has_at_most_four_fraction_digits() =>
        Assert.True(Rounding.Ratio4(1, 7).Scale <= 4);
}
