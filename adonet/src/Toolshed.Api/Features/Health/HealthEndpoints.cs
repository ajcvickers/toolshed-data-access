namespace Toolshed.Api.Features.Health;

public static class HealthEndpoints
{
    /// <summary>OPS-1: no authentication; the host only starts listening once startup work is done.</summary>
    public static void MapHealth(this IEndpointRouteBuilder app) =>
        app.MapGet("/health", () => Results.Json(new { status = "ok" }));
}
