namespace Toolshed.Api.Infrastructure;

/// <summary>Conditional request headers (§8).</summary>
public static class Preconditions
{
    /// <summary>ETAG-3: true only when If-None-Match is exactly one strong ETag equal to the current one.</summary>
    public static bool IfNoneMatchHits(HttpRequest request, string currentEtag)
    {
        var values = request.Headers.IfNoneMatch;
        return values.Count == 1 && string.Equals(values[0]?.Trim(), currentEtag, StringComparison.Ordinal);
    }

    /// <summary>
    /// ETAG-2: 428 when If-Match is missing or empty; 412 unless it is exactly the current strong ETag
    /// (so `*`, lists and weak values fail). Null when the precondition holds.
    /// </summary>
    public static Reply? CheckIfMatch(HttpRequest request, string currentEtag)
    {
        var values = request.Headers.IfMatch;
        if (values.Count == 0 || (values.Count == 1 && string.IsNullOrWhiteSpace(values[0])))
            return Problems.Of(ProblemType.PreconditionRequired);
        return values.Count == 1 && string.Equals(values[0]!.Trim(), currentEtag, StringComparison.Ordinal)
            ? null
            : Problems.Of(ProblemType.PreconditionFailed);
    }
}
