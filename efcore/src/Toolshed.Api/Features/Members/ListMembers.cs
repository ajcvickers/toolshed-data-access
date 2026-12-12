using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>MEM-6: GET /members (staff), paginated, sorted by createdAt then id.</summary>
public static class ListMembers
{
    private const string Endpoint = "members";
    private static readonly KeysetOrder<Member> Order = KeysetOrder<Member>.By(m => m.CreatedAt, KeyCodecs.Timestamp);

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db, CursorCodec cursors)
    {

        var errors = new Errors();
        var query = new QueryReader(http.Request.Query, errors);
        var roles = query.EnumSet<Role>("role");
        var statuses = query.EnumSet<MemberStatus>("status");
        var text = query.Single("q", emptyIsAbsent: true);
        var page = PageRequest.Read(query);
        if (errors.Any) return Problems.Validation(errors);

        var filterKey = new FilterKey()
            .AddSet("role", roles.Select(WireEnum.Name))
            .AddSet("status", statuses.Select(WireEnum.Name))
            .Add("q", text.Ok ? text.Value : null)
            .ToString();

        var members = db.Members.AsNoTracking();
        if (roles.Count > 0) members = members.Where(m => roles.Contains(m.Role));
        if (statuses.Count > 0) members = members.Where(m => statuses.Contains(m.Status));
        if (text.Ok)
        {
            var lower = Text.Lower(text.Value);
            members = members.Where(m => m.EmailLower.Contains(lower) || m.DisplayNameLower.Contains(lower));
        }

        var pager = new Pager<Member>(cursors, Endpoint, filterKey, page, Order);
        if (pager.Query(members) is not { } pageQuery) return Problems.Of(ProblemType.InvalidCursor);
        var rows = await pageQuery.WithBalance(db).ToListAsync();
        var next = pager.NextCursor(rows, row => row.Member);
        return Reply.Ok(new Page<MemberDto>(rows.Select(MemberDto.From).ToList(), next));
    }
}
