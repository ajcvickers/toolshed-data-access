using Microsoft.AspNetCore.Http.Features;
using Npgsql;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Clock;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Errors;
using Toolshed.Infrastructure.Idempotency;

namespace Toolshed.Infrastructure.Http;

/// <summary>
/// Ends every API request's unit of work (<see cref="RequestDb"/>): when the handler succeeds, its transaction commits
/// before the response is written, so a client never sees a success that was not committed. On an exception nothing is
/// committed.
/// <para>
/// For endpoints carrying <see cref="Idempotent"/> with a valid key, it also implements §7 (GEN-8 step 2): it claims the
/// key or answers from the stored record (replay, 422 reuse, 409 in progress) before the handler runs, and stores the
/// handler's response in the handler's own transaction, so the work and its stored response commit together. A problem
/// response (4xx) rolls the work back and is stored on its own; a 5xx is not stored and frees the key (IDEM-2). A claimed
/// request runs to completion even if the client goes away, so a retry gets the real response.
/// </para>
/// </summary>
public sealed class RequestTransactionFilter(NpgsqlDataSource dataSource, ILogger<RequestTransactionFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var db = http.RequestServices.GetRequiredService<RequestDb>();
        // Every API route is authenticated, so there is always a caller here.
        var key = http.GetEndpoint()?.Metadata.GetMetadata<Idempotent>() is not null ? IdempotencyKey.ReadValid(http.Request) : null;
        if (key is null)
        {
            try
            {
                var result = await next(context);
                await db.CommitAsync();
                return result;
            }
            catch
            {
                await RollBackQuietlyAsync(db); // release row locks before the error response is written
                throw;
            }
        }

        var clock = http.RequestServices.GetRequiredService<IClock>();
        var body = await ReadBodyAsync(http.Request);
        var claim = new IdempotencyClaim(
            http.GetCaller().MemberId, key, Fingerprint.Compute(http.Request.Method, RawPath(http), body), clock.UtcNow);
        var connection = await db.ConnectionAsync(http.RequestAborted);
        if (await IdempotencyStore.ClaimOrFindAsync(connection, claim) is { } stored)
        {
            if (!stored.Fingerprint.AsSpan().SequenceEqual(claim.Fingerprint))
            {
                throw Problem.IdempotencyKeyReuse(); // IDEM-3: compared first, even while the first is in progress
            }
            if (!stored.Completed)
            {
                throw Problem.IdempotencyKeyInProgress();
            }
            await WriteAsync(http, stored.Response);
            return Results.Empty;
        }

        var aborted = http.RequestAborted;
        http.RequestAborted = CancellationToken.None;
        try
        {
            StoredResponse response;
            try
            {
                var result = await next(context);
                response = await RenderAsync(http, result as IResult
                    ?? throw new InvalidOperationException("Idempotent endpoints must return an IResult."));
            }
            catch (ApiException problem)
            {
                await db.RollbackAsync();
                response = await RenderAsync(http, new ProblemResult(problem));
                await IdempotencyStore.CompleteAsync(connection, claim, response);
                await WriteAsync(http, response);
                return Results.Empty;
            }

            if (response.Status >= 500)
            {
                await AbandonAsync(db, claim);
            }
            else
            {
                var transaction = db.Transaction ?? (await db.BeginAsync()).Transaction;
                await IdempotencyStore.CompleteAsync(connection, claim, response, transaction);
                await db.CommitAsync();
            }
            await WriteAsync(http, response);
            return Results.Empty;
        }
        catch
        {
            await AbandonAsync(db, claim);
            throw;
        }
        finally
        {
            http.RequestAborted = aborted;
        }
    }

    /// <summary>
    /// After a failure: rolls the work back and frees the key (5xx responses are not stored, IDEM-2). The key is freed on a
    /// fresh connection, because the failure may have been the request's own connection breaking; cleanup errors are
    /// logged, never thrown, so the original error is the one reported.
    /// </summary>
    private async Task AbandonAsync(RequestDb db, IdempotencyClaim claim)
    {
        await RollBackQuietlyAsync(db);
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(CancellationToken.None);
            await IdempotencyStore.ReleaseAsync(connection, claim);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not free idempotency key {Key} of member {MemberId}; it stays in progress until it expires or the server restarts",
                claim.Key, claim.MemberId);
        }
    }

    private async Task RollBackQuietlyAsync(RequestDb db)
    {
        try
        {
            await db.RollbackAsync();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Rolling back the request transaction failed");
        }
    }

    /// <summary>Runs <paramref name="result"/> against a buffer and captures what it wrote.</summary>
    private static async Task<StoredResponse> RenderAsync(HttpContext http, IResult result)
    {
        var original = http.Response.Body;
        using var buffer = new MemoryStream();
        http.Response.Body = buffer;
        try
        {
            await result.ExecuteAsync(http);
        }
        finally
        {
            http.Response.Body = original;
        }
        var location = http.Response.Headers.Location;
        return new StoredResponse(
            http.Response.StatusCode, http.Response.ContentType, buffer.ToArray(), location.Count > 0 ? location.ToString() : null);
    }

    private static async Task WriteAsync(HttpContext http, StoredResponse response)
    {
        http.Response.StatusCode = response.Status;
        http.Response.ContentType = response.ContentType;
        if (response.Location is not null)
        {
            http.Response.Headers.Location = response.Location;
        }
        await http.Response.Body.WriteAsync(response.Body, http.RequestAborted);
    }

    private sealed class ProblemResult(ApiException problem) : IResult
    {
        public Task ExecuteAsync(HttpContext http) => ProblemMiddleware.WriteAsync(http, problem);
    }

    private static async Task<byte[]> ReadBodyAsync(HttpRequest request)
    {
        request.EnableBuffering();
        using var copy = new MemoryStream();
        await request.Body.CopyToAsync(copy, request.HttpContext.RequestAborted);
        request.Body.Position = 0;
        return copy.ToArray();
    }

    /// <summary>The path as received, without the query string (IDEM-2).</summary>
    private static string RawPath(HttpContext http)
    {
        var target = http.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(target))
        {
            return (http.Request.PathBase + http.Request.Path).ToString();
        }
        var query = target.IndexOf('?');
        return query < 0 ? target : target[..query];
    }
}
