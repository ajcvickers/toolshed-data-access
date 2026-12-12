namespace Toolshed.Api.Infrastructure;

/// <summary>Roles in increasing order of privilege; each can do everything the one before it can (AUTH-3).</summary>
public enum Role
{
    Member = 0,
    Staff = 1,
    Admin = 2,
}

public static class Roles
{
    public static readonly string[] All = ["member", "staff", "admin"];

    public static Role Parse(string name) => name switch
    {
        "member" => Role.Member,
        "staff" => Role.Staff,
        "admin" => Role.Admin,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown role."),
    };
}

public static class MemberStatuses
{
    public const string Active = "active";
    public const string Suspended = "suspended";
    public static readonly string[] All = [Active, Suspended];
}

/// <summary>The authenticated member making the request.</summary>
public sealed record Caller(string Id, Role Role, bool Suspended)
{
    public bool AtLeast(Role role) => Role >= role;

    /// <summary>True for a member-role caller asking about someone else's resource (AUTH-5: answer 404).</summary>
    public bool CannotSee(string ownerId) => Role == Role.Member && ownerId != Id;
}

/// <summary>The GEN-8 step 4 and 5 checks, shared by every handler.</summary>
public static class Guard
{
    /// <summary>AUTH-6: 403 when the caller's role is below <paramref name="minimum"/>.</summary>
    public static void Role(Caller caller, Role minimum)
    {
        if (!caller.AtLeast(minimum)) throw Problems.Forbidden();
    }

    /// <summary>AUTH-4: suspended members cannot change state.</summary>
    public static void NotSuspended(Caller caller)
    {
        if (caller.Suspended) throw Problems.MemberSuspended();
    }
}
