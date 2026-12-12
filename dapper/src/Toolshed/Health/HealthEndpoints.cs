namespace Toolshed.Health;

public static class HealthEndpoints
{
    /// <summary>OPS-1: readiness probe. Needs no authentication.</summary>
    public static IEndpointRouteBuilder MapHealth(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health", () => Results.Json(new { status = "ok" }));
        return app;
    }
}
