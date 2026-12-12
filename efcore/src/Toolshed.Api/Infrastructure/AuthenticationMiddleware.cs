using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// AUTH-1: every route except /health and /_test/* needs a valid bearer key. Also takes the request's
/// clock reading, so every rule in one request sees the same "now" and "today".
/// </summary>
public sealed class AuthenticationMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, RequestContext context, ToolshedDb db, IClock clock,
        ExpirySweeper sweeper)
    {
        var path = http.Request.Path;
        if (path.Equals("/health", StringComparison.Ordinal) || path.StartsWithSegments("/_test", StringComparison.Ordinal))
        {
            await next(http);
            return;
        }

        context.Now = clock.UtcNow;
        context.Today = DateOnly.FromDateTime(context.Now.UtcDateTime);

        var caller = await AuthenticateAsync(http.Request, db);
        if (caller is null)
        {
            await Problems.Of(ProblemType.Unauthenticated).ExecuteAsync(http);
            return;
        }
        context.Caller = caller;
        await sweeper.EnsureSweptAsync(context.Today);
        await next(http);
    }

    private static async Task<Caller?> AuthenticateAsync(HttpRequest request, ToolshedDb db)
    {
        var header = request.Headers.Authorization;
        if (header.Count != 1 || header[0] is not { } value) return null;

        var space = value.IndexOf(' ');
        if (space < 0 || !value[..space].Equals("Bearer", StringComparison.OrdinalIgnoreCase)) return null;
        var key = value[(space + 1)..];
        if (key.Length == 0) return null;

        var hash = ApiKeys.Hash(key);
        return await db.Members.AsNoTracking()
            .Where(m => m.ApiKeyHash == hash)
            .Select(m => new Caller(m.Id, m.Role, m.Status, m.IsBuiltIn))
            .SingleOrDefaultAsync();
    }
}
