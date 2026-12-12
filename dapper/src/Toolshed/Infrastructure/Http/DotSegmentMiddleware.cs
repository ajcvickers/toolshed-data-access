using Microsoft.AspNetCore.Http.Features;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Infrastructure.Http;

/// <summary>
/// GEN-3: a path ID of <c>.</c> or <c>..</c> identifies no resource, so it gives 404. Kestrel removes dot segments from the
/// path before routing (<c>/members/.</c> would reach the list), so this checks the request target as received.
/// </summary>
public sealed class DotSegmentMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext http)
    {
        var target = http.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (!string.IsNullOrEmpty(target) && HasDotSegment(target))
        {
            throw Problem.NotFound();
        }
        return next(http);
    }

    /// <summary>Whether the path of <paramref name="target"/> has a <c>.</c> or <c>..</c> segment, percent-encoded or not.</summary>
    public static bool HasDotSegment(string target)
    {
        var query = target.IndexOf('?');
        var path = query < 0 ? target : target[..query];
        foreach (var segment in path.Split('/'))
        {
            var decoded = segment.Contains('%') ? Uri.UnescapeDataString(segment) : segment;
            if (decoded is "." or "..")
            {
                return true;
            }
        }
        return false;
    }
}
