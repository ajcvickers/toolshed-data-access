using Microsoft.AspNetCore.Http.Features;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// GEN-3/GEN-14: Kestrel removes "." and ".." path segments before routing, so "/tools/." would reach "/tools/".
/// A request target with such a segment (also percent-encoded) names no route and no resource: it gives 404.
/// </summary>
public static class DotSegments
{
    public static IApplicationBuilder UseDotSegmentRejection(this IApplicationBuilder app) =>
        app.Use(async (http, next) =>
        {
            if (HasDotSegment(http.Features.Get<IHttpRequestFeature>()?.RawTarget))
            {
                await Problems.NotFound().ExecuteAsync(http);
                return;
            }
            await next(http);
        });

    public static bool HasDotSegment(string? rawTarget)
    {
        if (string.IsNullOrEmpty(rawTarget)) return false;
        var query = rawTarget.IndexOf('?', StringComparison.Ordinal);
        var path = query < 0 ? rawTarget : rawTarget[..query];
        foreach (var segment in path.Split('/'))
        {
            var decoded = segment.Replace("%2E", ".", StringComparison.OrdinalIgnoreCase);
            if (decoded is "." or "..") return true;
        }
        return false;
    }
}
