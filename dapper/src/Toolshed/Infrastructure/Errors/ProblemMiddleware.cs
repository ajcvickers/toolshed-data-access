using System.Text.Json;

namespace Toolshed.Infrastructure.Errors;

/// <summary>
/// Renders every error as problem details (GEN-6): thrown <see cref="ApiException"/>s, unhandled exceptions (500), and
/// requests that match no route (GEN-14, 404 <c>not-found</c>).
/// </summary>
public sealed class ProblemMiddleware(RequestDelegate next, ILogger<ProblemMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
            if (context.Response is { HasStarted: false, StatusCode: 404 } && context.GetEndpoint() is null)
            {
                await WriteAsync(context, Problem.NotFound());
            }
        }
        catch (ApiException problem) when (!context.Response.HasStarted)
        {
            await WriteAsync(context, problem);
        }
        catch (BadHttpRequestException) when (!context.Response.HasStarted)
        {
            // The server could not read the request (for example a body over Kestrel's size limit): a client error.
            await WriteAsync(context, Problem.Validation(new Dictionary<string, string[]>()));
        }
        catch (Exception exception) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            logger.LogError(exception, "Unhandled exception for {Method} {Route} ({RequestId})", context.Request.Method,
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)", context.TraceIdentifier);
            await WriteAsync(context, new ApiException(500, "internal", "An unexpected error occurred."));
        }
    }

    public static async Task WriteAsync(HttpContext context, ApiException problem)
    {
        context.Response.Clear();
        context.Response.StatusCode = problem.Status;
        context.Response.ContentType = "application/problem+json";

        var body = new Dictionary<string, object>
        {
            ["type"] = Problem.TypeBase + problem.TypeName,
            ["title"] = problem.Title,
            ["status"] = problem.Status,
        };
        if (problem.Errors is not null)
        {
            body["errors"] = problem.Errors;
        }

        await JsonSerializer.SerializeAsync(context.Response.Body, body, cancellationToken: context.RequestAborted);
    }
}
