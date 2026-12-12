using Dapper;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Infrastructure.Auth;

/// <summary>
/// AUTH-1: every request except <c>/health</c> and <c>/_test/*</c> needs <c>Authorization: Bearer &lt;apiKey&gt;</c>.
/// A missing, malformed or unknown key gives 401 <c>unauthenticated</c>.
/// </summary>
public sealed class AuthenticationMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, RequestDb db)
    {
        if (context.Request.Path.StartsWithSegments("/health") || context.Request.Path.StartsWithSegments("/_test"))
        {
            await next(context);
            return;
        }

        var apiKey = ReadBearerKey(context.Request) ?? throw Problem.Unauthenticated();
        context.SetCaller(await FindCallerAsync(db, apiKey, context.RequestAborted) ?? throw Problem.Unauthenticated());
        await next(context);
    }

    private static string? ReadBearerKey(HttpRequest request)
    {
        if (request.Headers.Authorization is not [{ } header])
        {
            return null;
        }
        var space = header.IndexOf(' ');
        if (space < 0 || !header.AsSpan(0, space).Equals("Bearer", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var key = header[(space + 1)..];
        return key.Length > 0 ? key : null;
    }

    private static async Task<Caller?> FindCallerAsync(RequestDb db, string apiKey, CancellationToken cancellationToken)
    {
        var connection = await db.ConnectionAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<(string Id, string Role, string Status)?>(
            "select id, role, status from members where api_key_hash = @hash",
            new { hash = ApiKeys.Hash(apiKey) });
        return row is var (id, role, status) ? new Caller(id, RoleNames.Parse(role), status == "suspended") : null;
    }
}
