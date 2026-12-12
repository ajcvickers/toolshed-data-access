using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

public static class ToolEndpoints
{
    public static void MapTools(this RouteGroupBuilder api)
    {
        api.MapPost("/tools", CreateAsync);
        api.MapPost("/tools/import", ToolImport.HandleAsync);
        api.MapGet("/tools", ToolSearch.HandleAsync);
        api.MapGet("/tools/{id}", GetAsync);
        api.MapGet("/tools/{id}/availability", ToolAvailability.HandleAsync);
        api.MapPatch("/tools/{id}", PatchAsync);
        api.MapDelete("/tools/{id}", RetireAsync);
    }

    /// <summary>TOOL-1: staff create tools.</summary>
    private static async Task<IResult> CreateAsync(HttpContext http, NpgsqlDataSource db, AppClock clock)
    {
        var caller = http.Caller();
        Guard.Role(caller, Role.Staff);
        Guard.NotSuspended(caller);

        var errors = new ValidationErrors();
        var input = ToolValidation.ValidateNew((await RequestBody.ReadAsync(http.Request)).Reader(errors));
        errors.ThrowIfAny();

        await using var conn = await db.OpenConnectionAsync();
        try
        {
            var tool = await ToolQueries.InsertAsync(conn, null, input!, clock.Now);
            return ApiResult.Created(tool.ToResponse(), $"/tools/{tool.Id}", tool.ETag);
        }
        catch (PostgresException ex) when (Db.IsUniqueViolation(ex, ToolQueries.AssetTagUniqueIndex))
        {
            throw Problems.Conflict(ProblemTypes.DuplicateAssetTag);
        }
    }

    /// <summary>TOOL-3: any role; retired tools are still returned.</summary>
    private static async Task<IResult> GetAsync(HttpContext http, NpgsqlDataSource db, string id)
    {
        await using var conn = await db.OpenConnectionAsync();
        var tool = await ToolQueries.GetAsync(conn, null, id) ?? throw Problems.NotFound();
        return ETags.IfNoneMatchHits(http.Request, tool.ETag)
            ? ApiResult.NotModified(tool.ETag)
            : ApiResult.Ok(tool.ToResponse(), tool.ETag);
    }

    /// <summary>TOOL-4: staff merge-patch a tool, retired or not.</summary>
    private static async Task<IResult> PatchAsync(HttpContext http, NpgsqlDataSource db, string id)
    {
        var caller = http.Caller();
        await using var conn = await db.OpenConnectionAsync();
        var current = await ToolQueries.GetAsync(conn, null, id) ?? throw Problems.NotFound();
        Guard.Role(caller, Role.Staff);
        Guard.NotSuspended(caller);
        ETags.RequireIfMatch(http.Request, current.ETag);

        var errors = new ValidationErrors();
        var body = (await RequestBody.ReadAsync(http.Request)).Reader(errors);
        ToolValidation.ApplyPatch(body, current.Fields);
        errors.ThrowIfAny();

        await using var tx = await conn.BeginTransactionAsync();
        var locked = await ToolQueries.GetAsync(conn, tx, id, forUpdate: true) ?? throw Problems.NotFound();
        ETags.RequireIfMatch(http.Request, locked.ETag);
        var fields = ToolValidation.ApplyPatch(body, locked.Fields);
        if (!ToolQueries.Differs(fields, locked.Fields))
            return ApiResult.Ok(locked.ToResponse(), locked.ETag);

        var updated = locked with { Fields = fields, Version = locked.Version + 1 };
        try
        {
            await ToolQueries.UpdateAsync(conn, tx, updated);
            await tx.CommitAsync();
        }
        catch (PostgresException ex) when (Db.IsUniqueViolation(ex, ToolQueries.AssetTagUniqueIndex) || Db.IsDeadlock(ex))
        {
            // A deadlock here can only come from two PATCHes swapping asset tags: each waits on the other's new
            // index entry. Run one at a time, both would fail as duplicates.
            throw Problems.Conflict(ProblemTypes.DuplicateAssetTag);
        }

        return ApiResult.Ok(updated.ToResponse(), updated.ETag);
    }

    /// <summary>TOOL-5: staff retire a tool that has no reserved reservation and no active loan.</summary>
    private static async Task<IResult> RetireAsync(HttpContext http, NpgsqlDataSource db, string id)
    {
        var caller = http.Caller();
        await using var conn = await db.OpenConnectionAsync();
        var current = await ToolQueries.GetAsync(conn, null, id) ?? throw Problems.NotFound();
        Guard.Role(caller, Role.Staff);
        Guard.NotSuspended(caller);
        ETags.RequireIfMatch(http.Request, current.ETag);

        await using var tx = await conn.BeginTransactionAsync();
        var locked = await ToolQueries.GetAsync(conn, tx, id, forUpdate: true) ?? throw Problems.NotFound();
        ETags.RequireIfMatch(http.Request, locked.ETag);

        var inUse = await conn.ScalarAsync<bool>("""
            SELECT EXISTS (SELECT 1 FROM reservations WHERE tool_id = @id AND status = 'reserved')
                OR EXISTS (SELECT 1 FROM loans WHERE tool_id = @id AND status = 'active')
            """, tx, ("id", id));
        if (inUse) throw Problems.Conflict(ProblemTypes.ToolInUse);

        if (!locked.Retired)
            await ToolQueries.RetireAsync(conn, tx, id);
        await tx.CommitAsync();
        return ApiResult.NoContent();
    }
}
