using Toolshed.Infrastructure.Errors;

namespace Toolshed.Infrastructure.Auth;

/// <summary>AUTH-3: each role can do everything the role before it can.</summary>
public enum Role
{
    Member = 0,
    Staff = 1,
    Admin = 2,
}

public static class RoleNames
{
    public static readonly IReadOnlyList<string> All = ["member", "staff", "admin"];

    public static string ToWire(Role role) => All[(int)role];

    public static Role Parse(string name) =>
        TryParse(name, out var role) ? role : throw new ArgumentException($"Unknown role '{name}'.", nameof(name));

    public static bool TryParse(string name, out Role role)
    {
        var index = All.IndexOf(name);
        role = (Role)Math.Max(index, 0);
        return index >= 0;
    }

    private static int IndexOf(this IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], name, StringComparison.Ordinal)) return i;
        }
        return -1;
    }
}

/// <summary>The authenticated member making the request.</summary>
public sealed record Caller(string MemberId, Role Role, bool Suspended)
{
    public bool IsStaff => Role >= Role.Staff;

    /// <summary>AUTH-6: 403 <c>forbidden</c> when the caller's role is below <paramref name="minimum"/>.</summary>
    public void RequireRole(Role minimum)
    {
        if (Role < minimum) throw Problem.Forbidden();
    }

    /// <summary>
    /// AUTH-5: a member-role caller naming a resource that belongs to another member gets 404, as if it did not exist.
    /// Staff and admins see every member's resources.
    /// </summary>
    public void RequireVisible(string ownerMemberId)
    {
        if (!IsStaff && !string.Equals(ownerMemberId, MemberId, StringComparison.Ordinal)) throw Problem.NotFound();
    }

    /// <summary>AUTH-4: suspended members may not change state.</summary>
    public void EnsureNotSuspended()
    {
        if (Suspended) throw Problem.MemberSuspended();
    }
}

public static class CallerHttpContextExtensions
{
    private static readonly object Key = typeof(Caller);

    public static Caller GetCaller(this HttpContext context) =>
        context.Items[Key] as Caller
        ?? throw new InvalidOperationException("The request has no authenticated caller.");

    /// <summary>Whether the request was authenticated (every request except <c>/health</c> and <c>/_test/*</c>).</summary>
    public static bool HasCaller(this HttpContext context) => context.Items.ContainsKey(Key);

    internal static void SetCaller(this HttpContext context, Caller caller) => context.Items[Key] = caller;
}
