namespace Toolshed.Api.Infrastructure;

/// <summary>Writes <see cref="ProblemException"/>s, and any unexpected exception, as problem details.</summary>
public sealed class ProblemMiddleware(RequestDelegate next, ILogger<ProblemMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (ProblemException problem) when (!context.Response.HasStarted)
        {
            await ApiResult.FromProblem(problem).ExecuteAsync(context);
        }
        catch (BadHttpRequestException bad) when (!context.Response.HasStarted)
        {
            // Kestrel rejected the request itself. A body over MaxRequestBodySize (Program.cs) is 413, which no §13 type
            // covers; any other unreadable body (bad framing, a body timeout) is answered like invalid JSON (GEN-7).
            var problem = bad.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? new ProblemException(ProblemTypes.PayloadTooLarge, bad.StatusCode)
                : Problems.Validation(new ValidationErrors());
            await ApiResult.FromProblem(problem).ExecuteAsync(context);
        }
        catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            logger.LogError(ex, "Unhandled exception for {Method} {Path} {RequestId}", context.Request.Method,
                context.Request.Path.Value, context.TraceIdentifier);
            await ApiResult.InternalError().ExecuteAsync(context);
        }
    }
}
