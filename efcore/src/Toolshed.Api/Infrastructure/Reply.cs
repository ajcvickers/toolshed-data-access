using System.Text.Json;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Every handler returns a Reply: status, optional JSON body and headers. Keeping the response as
/// data lets the idempotency filter store and replay exactly what was sent.
/// </summary>
public sealed class Reply : IResult
{
    public const string JsonContentType = "application/json";
    public const string ProblemContentType = "application/problem+json";

    private Reply(int status, object? body, string contentType)
    {
        Status = status;
        Body = body;
        ContentType = contentType;
    }

    public int Status { get; }
    public object? Body { get; }
    public string ContentType { get; }
    public string? Location { get; private init; }
    public string? ETag { get; private init; }

    public static Reply Ok(object body, string? etag = null) => new(200, body, JsonContentType) { ETag = etag };

    public static Reply Created(object body, string? location = null, string? etag = null) =>
        new(201, body, JsonContentType) { Location = location, ETag = etag };

    public static Reply NoContent() => new(204, null, JsonContentType);

    public static Reply NotModified(string etag) => new(304, null, JsonContentType) { ETag = etag };

    public static Reply Problem(int status, object body) => new(status, body, ProblemContentType);

    private byte[]? _bodyBytes;

    /// <summary>The serialized body (computed once: it is both stored for idempotency and written).</summary>
    public byte[] BodyBytes() =>
        _bodyBytes ??= Body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(Body, Body.GetType(), Json.Options);

    /// <summary>The errors of a 400 validation problem, or null for any other reply.</summary>
    public IReadOnlyDictionary<string, string[]>? ValidationErrors => (Body as Problems.ValidationProblemBody)?.Errors;

    public Task ExecuteAsync(HttpContext httpContext) =>
        Write(httpContext.Response, Status, ContentType, BodyBytes(), Location, ETag);

    /// <summary>Writes a response; also used to replay stored idempotent responses.</summary>
    public static async Task Write(HttpResponse response, int status, string contentType, byte[] body,
        string? location, string? etag)
    {
        response.StatusCode = status;
        if (location is not null) response.Headers.Location = location;
        if (etag is not null) response.Headers.ETag = etag;
        if (body.Length > 0)
        {
            response.ContentType = contentType;
            response.ContentLength = body.Length;
            await response.Body.WriteAsync(body);
        }
    }
}
