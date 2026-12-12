using System.Text.Json;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// The outcome of a handler: status, optional JSON body and the headers the spec defines. Kept as data so that
/// idempotent endpoints can store and replay it (IDEM-2).
/// </summary>
public sealed record ApiResult(
    int Status,
    object? Body = null,
    string? Location = null,
    string? ETag = null,
    string ContentType = "application/json") : IResult
{
    private const string ProblemContentType = "application/problem+json";

    /// <summary>Body bytes already serialized, used when replaying a stored response.</summary>
    public byte[]? RawBody { get; init; }

    public static ApiResult Ok(object body, string? etag = null) => new(200, body, ETag: etag);

    public static ApiResult Created(object body, string? location = null, string? etag = null) =>
        new(201, body, location, etag);

    public static ApiResult NoContent() => new(204);

    public static ApiResult NotModified(string etag) => new(304, ETag: etag);

    public static ApiResult FromProblem(ProblemException problem)
    {
        var body = new Dictionary<string, object>
        {
            ["type"] = ProblemTypes.Uri(problem.Slug),
            ["title"] = ProblemTypes.Title(problem.Slug),
            ["status"] = problem.Status,
        };
        if (problem.Errors is not null) body["errors"] = problem.Errors;
        return new ApiResult(problem.Status, body, ContentType: ProblemContentType);
    }

    public static ApiResult InternalError() => new(500, new Dictionary<string, object>
    {
        ["type"] = "about:blank",
        ["title"] = "Internal server error",
        ["status"] = 500,
    }, ContentType: ProblemContentType);

    public byte[]? SerializeBody() =>
        RawBody ?? (Body is null ? null : JsonSerializer.SerializeToUtf8Bytes(Body, Body.GetType(), Json.Options));

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var response = httpContext.Response;
        response.StatusCode = Status;
        if (Location is not null) response.Headers.Location = Location;
        if (ETag is not null) response.Headers.ETag = ETag;

        var bytes = SerializeBody();
        if (bytes is null) return;
        response.ContentType = ContentType;
        response.ContentLength = bytes.Length;
        await response.Body.WriteAsync(bytes, httpContext.RequestAborted);
    }
}
