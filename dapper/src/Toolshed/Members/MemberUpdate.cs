using System.Text.Json;
using Toolshed.Infrastructure.Json;
using Npgsql;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Members;

/// <summary>MEM-7: the rules for patching a member's <c>displayName</c>, <c>role</c> and <c>status</c>.</summary>
public static class MemberUpdate
{
    /// <summary>
    /// MEM-7's limits (GEN-8 step 4): a non-admin may patch only their own record, and only <c>displayName</c>. Judged on
    /// the raw <paramref name="patch"/>, before validation.
    /// </summary>
    public static bool IsForbidden(Caller caller, MemberRow member, JsonElement? patch) =>
        caller.Role < Role.Admin
        && (member.Id != caller.MemberId || Changes(patch, "role", member.Role) || Changes(patch, "status", member.Status));

    /// <summary>
    /// Applies the validated changes (<c>null</c> = absent, left unchanged) to <paramref name="member"/>, whose row the
    /// caller has locked, and returns the member as updated. Changing the built-in admin's <c>role</c> or <c>status</c>
    /// gives 409 <c>protected-member</c>.
    /// </summary>
    public static async Task<MemberRow> ApplyAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, MemberRow member,
        string? displayName, string? role, string? status)
    {
        var newRole = role ?? member.Role;
        var newStatus = status ?? member.Status;
        if (member.IsBuiltinAdmin && (newRole != member.Role || newStatus != member.Status))
        {
            throw Problem.ProtectedMember();
        }
        await MemberQueries.UpdateAsync(connection, transaction, member.Id, displayName ?? member.DisplayName, newRole, newStatus);
        return await MemberQueries.FindAsync(connection, member.Id, transaction) ?? throw Problem.NotFound();
    }

    /// <summary>
    /// Whether a non-admin's patch changes <paramref name="name"/>. Sending the current value is not a change; any other
    /// value, including <c>null</c> and values that are not valid, is.
    /// </summary>
    private static bool Changes(JsonElement? patch, string name, string current) =>
        patch is { } body
        && body.TryGetProperty(name, out var value)
        && !(JsonBody.TryGetStorableString(value, out var text) && text == current);

    /// <summary>The role and status changes, and whether the display name changed, for the audit log.</summary>
    public static string Describe(MemberRow before, MemberRow after) => string.Join(", ", new[]
    {
        before.Role != after.Role ? $"role {after.Role}" : null,
        before.Status != after.Status ? $"status {after.Status}" : null,
        before.DisplayName != after.DisplayName ? "display name" : null,
    }.Where(change => change is not null));
}
