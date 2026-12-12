namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Strong ETags for members and tools (§8). An ETag is the resource id and its row version, which changes only when
/// a tracked property changes. Including the id means one resource's ETag never matches another's. Conditional
/// headers are compared, trimmed, to that exact string.
/// </summary>
public static class ETags
{
    public static string Format(string id, int version) => $"\"{id}.{version}\"";

    /// <summary>ETAG-2: 428 when If-Match is missing or blank, 412 when it is anything but the current ETag.</summary>
    public static void RequireIfMatch(HttpRequest request, string currentETag)
    {
        var value = request.Headers.IfMatch.ToString().Trim();
        if (value.Length == 0) throw Problems.PreconditionRequired();
        if (value != currentETag) throw Problems.PreconditionFailed();
    }

    /// <summary>ETAG-3: true when If-None-Match is exactly the current ETag, so the response is a 304.</summary>
    public static bool IfNoneMatchHits(HttpRequest request, string currentETag) =>
        request.Headers.IfNoneMatch.ToString().Trim() == currentETag;
}
