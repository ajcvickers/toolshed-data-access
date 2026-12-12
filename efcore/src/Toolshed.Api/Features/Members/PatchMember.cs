using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>MEM-7: PATCH /members/{id} with If-Match.</summary>
public static class PatchMember
{
    public static async Task<Reply> Handle(string id, HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var body = await JsonBody.ReadAsync(http);
        await using var transaction = await db.BeginWorkAsync();
        var member = (await db.LockMemberAsync(id))!;
        if (Preconditions.CheckIfMatch(http.Request, ETags.For(member.Id, member.Version)) is { } failed) return failed;
        if (!body.IsObject) return Problems.InvalidBody();

        var errors = new Errors();
        var displayName = body.Has("displayName") ? MemberRules.ReadDisplayName(body, errors) : Input<string>.Absent;
        var role = ReadNonNull<Role>(body, "role", errors);
        var status = ReadNonNull<MemberStatus>(body, "status", errors);
        if (errors.Any) return Problems.Validation(errors);

        if (member.IsBuiltIn && ((role.Ok && role.Value != member.Role) || (status.Ok && status.Value != member.Status)))
            return Problems.Of(ProblemType.ProtectedMember);

        if (displayName.Ok)
        {
            member.DisplayName = displayName.Value;
            member.DisplayNameLower = Text.Lower(displayName.Value);
        }
        if (role.Ok) member.Role = role.Value;
        if (status.Ok) member.Status = status.Value;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        var row = await db.Members.AsNoTracking().Where(m => m.Id == id).WithBalance(db).SingleAsync();
        return Reply.Ok(MemberDto.From(row), ETags.For(member.Id, member.Version));
    }

    /// <summary>
    /// MEM-7 (GEN-8 step 4): admins may patch anyone. Members and staff may patch only themselves, and only
    /// displayName: sending role or status with anything but the current value is forbidden.
    /// </summary>
    public static async ValueTask<bool> MayPatch(AccessContext access)
    {
        if (access.Caller.IsAdmin) return true;
        var member = access.Resource<Member>();
        if (member.Id != access.Caller.Id) return false;
        var body = await access.BodyAsync();
        return !Changes(body, "role", WireEnum.Name(member.Role)) && !Changes(body, "status", WireEnum.Name(member.Status));
    }

    /// <summary>True when the body sends the property with anything other than the current value (MEM-7).</summary>
    private static bool Changes(JsonBody body, string name, string current) =>
        body.Get(name) is { } value && !(value.ValueKind == JsonValueKind.String && value.GetString() == current);

    private static Input<T> ReadNonNull<T>(JsonBody body, string name, Errors errors) where T : struct, Enum
    {
        var input = body.Enum<T>(name, errors);
        if (input.Presence == Presence.Null) errors.Add(name, "must not be null.");
        return input;
    }
}
