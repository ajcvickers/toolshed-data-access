using Toolshed.Infrastructure.Clock;

namespace Toolshed.Tests.Unit;

/// <summary>One request reads one instant, so its "today" and its timestamps can't straddle midnight.</summary>
public class RequestClockTests
{
    private sealed class ManualClock : IClock
    {
        public DateTime Now { get; set; }
        public DateTime UtcNow => Now;
        public DateOnly Today => DateOnly.FromDateTime(Now);
    }

    private static readonly DateTime BeforeMidnight = new(2030, 3, 1, 23, 59, 59, DateTimeKind.Utc);

    [Fact]
    public void Every_read_in_a_request_sees_the_first_instant()
    {
        var server = new ManualClock { Now = BeforeMidnight };
        var request = new RequestClock(server);

        var first = request.UtcNow;
        server.Now = BeforeMidnight.AddSeconds(1);

        Assert.Equal(BeforeMidnight, first);
        Assert.Equal(BeforeMidnight, request.UtcNow);
        Assert.Equal(new DateOnly(2030, 3, 1), request.Today);
    }

    [Fact]
    public void Today_read_first_fixes_the_instant_too()
    {
        var server = new ManualClock { Now = BeforeMidnight };
        var request = new RequestClock(server);

        var today = request.Today;
        server.Now = BeforeMidnight.AddSeconds(1);

        Assert.Equal(new DateOnly(2030, 3, 1), today);
        Assert.Equal(BeforeMidnight, request.UtcNow);
    }
}
