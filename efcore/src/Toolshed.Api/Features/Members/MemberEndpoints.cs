using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

public static class MemberEndpoints
{
    public static void MapMembers(this IEndpointRouteBuilder app)
    {
        app.MapPost("/members", CreateMember.Handle).Access(Allowed.Admin);
        app.MapGet("/members", ListMembers.Handle).Access(Allowed.Staff);
        app.MapGet("/members/me", GetMember.Me).Access(Allowed.Anyone);
        app.MapGet("/members/{id}", GetMember.Handle).Access(Visible.Member, Allowed.Anyone);
        app.MapPatch("/members/{id}", PatchMember.Handle).Access(Visible.Member, PatchMember.MayPatch);
        app.MapPost("/members/{id}/api-key", RotateApiKey.Handle).Access(Visible.Member, Allowed.AdminOrSelf);
    }
}
