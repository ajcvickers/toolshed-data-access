using System.Diagnostics;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Logs one line per request: method, path, status, duration and request id. Never the query string, which can hold
/// emails and search terms; ASP.NET Core's own per-request logging, which includes it, is turned down in Program.cs.
/// </summary>
public sealed class RequestLogging(RequestDelegate next, ILogger<RequestLogging> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        Exception? failure = null;
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            logger.LogInformation("{Method} {Path} {Status} {ElapsedMs:0.0} ms {RequestId}",
                context.Request.Method, context.Request.Path.Value, Outcome(context, failure),
                Stopwatch.GetElapsedTime(started).TotalMilliseconds, context.TraceIdentifier);
        }
    }

    /// <summary>
    /// The status the client got. An exception that escapes the pipeline becomes a 500 from the server, unless the
    /// client is gone or the response had already started (then its status stands, and the response is cut short).
    /// </summary>
    private static string Outcome(HttpContext context, Exception? failure) =>
        failure is null ? context.Response.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : context.RequestAborted.IsCancellationRequested ? "aborted"
        : context.Response.HasStarted ? $"{context.Response.StatusCode} cut-short"
        : "500";
}
