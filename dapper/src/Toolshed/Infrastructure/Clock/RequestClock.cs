namespace Toolshed.Infrastructure.Clock;

/// <summary>
/// The clock as one request sees it: the server clock read once, at the first use, and then fixed. Every "today" and every
/// timestamp in a request agree, even when the request runs across midnight UTC. Registered per request as
/// <see cref="IClock"/>; the server-wide clock is <see cref="AppClock"/>.
/// </summary>
public sealed class RequestClock(IClock server) : IClock
{
    private DateTime? _now;

    public DateTime UtcNow => _now ??= server.UtcNow;

    public DateOnly Today => DateOnly.FromDateTime(UtcNow);
}
