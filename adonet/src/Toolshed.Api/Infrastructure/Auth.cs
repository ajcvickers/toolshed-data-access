using Npgsql;

namespace Toolshed.Api.Infrastructure;

/// <summary>Bearer API-key authentication (AUTH-1), applied to every route except /health and /_test/*.</summary>
public static class Auth
{
    private const string CallerKey = "toolshed.caller";
    private const string Scheme = "Bearer ";

    /// <summary>A route group whose endpoints require a valid API key.</summary>
    public static RouteGroupBuilder MapAuthenticated(this IEndpointRouteBuilder app) =>
        app.MapGroup("").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var caller = await AuthenticateAsync(http) ?? throw Problems.Unauthenticated();
            http.Items[CallerKey] = caller;
            await http.RequestServices.GetRequiredService<ExpirySweeper>().EnsureSweptAsync(http.RequestAborted);
            return await next(context);
        });

    public static Caller Caller(this HttpContext context) =>
        context.Items[CallerKey] as Caller ?? throw new InvalidOperationException("Endpoint is not authenticated.");

    private static async Task<Caller?> AuthenticateAsync(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var key = header[Scheme.Length..];
        if (key.Length == 0) return null;

        var dataSource = context.RequestServices.GetRequiredService<NpgsqlDataSource>();
        await using var conn = await dataSource.OpenConnectionAsync(context.RequestAborted);
        await using var reader = await conn.Sql(
                "SELECT id, role, status FROM members WHERE api_key_hash = @hash", null, ("hash", Ids.HashKey(key)))
            .ExecuteReaderAsync(context.RequestAborted);
        if (!await reader.ReadAsync(context.RequestAborted)) return null;
        return new Caller(
            reader.GetString(0), Roles.Parse(reader.GetString(1)), reader.GetString(2) == MemberStatuses.Suspended);
    }
}
