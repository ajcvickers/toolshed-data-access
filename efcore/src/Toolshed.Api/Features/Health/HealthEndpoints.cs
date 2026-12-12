using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Health;

public static class HealthEndpoints
{
    /// <summary>OPS-1: no authentication; the server listens only once the database is ready.</summary>
    public static void MapHealth(this IEndpointRouteBuilder app) =>
        app.MapGet("/health", () => Reply.Ok(new { status = "ok" }));
}
