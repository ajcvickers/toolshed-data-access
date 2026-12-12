using System.Diagnostics;

namespace Toolshed.Infrastructure.Http;

/// <summary>
/// One log line per request (category <c>Toolshed.Requests</c>): method, route pattern (never the raw path, which can
/// carry IDs of other members' resources), final status, elapsed milliseconds and the request id (which the 500 log line also carries). Outermost in the pipeline, so the status
/// is the one the client gets.
/// </summary>
public sealed class RequestLogMiddleware(RequestDelegate next, ILoggerFactory loggers)
{
    private readonly ILogger _logger = loggers.CreateLogger("Toolshed.Requests");

    public async Task InvokeAsync(HttpContext http)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(http);
        }
        finally
        {
            var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)";
            _logger.LogInformation("{Method} {Route} {Status} {ElapsedMs:0} ms ({RequestId})", http.Request.Method, route,
                http.Response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds, http.TraceIdentifier);
        }
    }
}
