using Toolshed.Infrastructure;

namespace Toolshed.Tests.Unit;

public class FormatsTests
{
    [Theory]
    [InlineData("2024-02-29", 2024, 2, 29)]
    [InlineData("0001-01-01", 1, 1, 1)]
    [InlineData("9999-12-31", 9999, 12, 31)]
    public void Parses_real_gregorian_dates(string input, int year, int month, int day)
    {
        Assert.True(Formats.TryParseDate(input, out var date));
        Assert.Equal(new DateOnly(year, month, day), date);
    }

    [Theory]
    [InlineData("2026-02-29")]
    [InlineData("0000-01-01")]
    [InlineData("2026-1-01")]
    [InlineData("2026-01-01\n")]
    [InlineData(" 2026-01-01")]
    [InlineData("２０２６-01-01")]
    [InlineData("2026-13-01")]
    [InlineData("2026-01-01T00:00:00Z")]
    [InlineData("")]
    public void Rejects_anything_else(string input)
    {
        Assert.False(Formats.TryParseDate(input, out _));
    }

    [Fact]
    public void Timestamp_is_whole_seconds_utc_with_z_suffix()
    {
        var value = new DateTime(2026, 3, 1, 14, 5, 0, 789, DateTimeKind.Utc);

        Assert.Equal("2026-03-01T14:05:00Z", Formats.Timestamp(value));
    }

    [Fact]
    public void Date_is_yyyy_mm_dd()
    {
        Assert.Equal("0042-03-01", Formats.Date(new DateOnly(42, 3, 1)));
    }

    [Fact]
    public void TruncateToSecond_drops_sub_second_ticks()
    {
        var value = new DateTime(2026, 3, 1, 14, 5, 7, 999, DateTimeKind.Utc).AddTicks(9);

        Assert.Equal(new DateTime(2026, 3, 1, 14, 5, 7, DateTimeKind.Utc), Formats.TruncateToSecond(value));
    }
}
