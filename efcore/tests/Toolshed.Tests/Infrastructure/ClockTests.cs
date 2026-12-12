using System.Globalization;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Infrastructure;

public class ClockTests
{
    [Fact]
    public void Offset_reads_back_the_set_value_exactly()
    {
        var real = DateTimeOffset.Parse("2026-03-01T00:00:00Z", CultureInfo.InvariantCulture).AddTicks(4567);
        var target = DateTimeOffset.Parse("2026-03-03T00:00:00Z", CultureInfo.InvariantCulture);
        var offset = ClockService.OffsetFor(target, real);
        Assert.Equal(target, ClockService.Read(real, offset));
    }
}
