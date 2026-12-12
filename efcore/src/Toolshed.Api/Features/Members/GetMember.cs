using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>MEM-4 and MEM-5: GET /members/me and GET /members/{id}.</summary>
public static class GetMember
{
    public static Task<Reply> Me(HttpContext http, RequestContext ctx, ToolshedDb db) => Handle(ctx.Caller.Id, http, db);

    public static async Task<Reply> Handle(string id, HttpContext http, ToolshedDb db)
    {
        // The member exists: the request pipeline found it (or it is the caller).
        var row = await db.Members.AsNoTracking().Where(m => m.Id == id).WithBalance(db).SingleAsync();

        var etag = ETags.For(row.Member.Id, row.Member.Version);
        return Preconditions.IfNoneMatchHits(http.Request, etag)
            ? Reply.NotModified(etag)
            : Reply.Ok(MemberDto.From(row), etag);
    }
}
