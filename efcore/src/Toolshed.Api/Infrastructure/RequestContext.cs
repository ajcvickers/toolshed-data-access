using Toolshed.Api.Domain;

namespace Toolshed.Api.Infrastructure;

public sealed record Caller(string Id, Role Role, MemberStatus Status, bool IsBuiltIn)
{
    public bool IsStaff => Role >= Role.Staff;
    public bool IsAdmin => Role == Role.Admin;
    public bool IsSuspended => Status == MemberStatus.Suspended;

    /// <summary>AUTH-5: a member-role caller sees only their own resources; staff and admins see everything.</summary>
    public bool CanSee(string ownerMemberId) => IsStaff || Id == ownerMemberId;
}

/// <summary>Per-request state set by the authentication middleware: the caller and one consistent clock reading.</summary>
public sealed class RequestContext
{
    public Caller Caller { get; set; } = null!;
    public DateTimeOffset Now { get; set; }
    public DateOnly Today { get; set; }

    /// <summary>The resource the path names, found by the request pipeline (GEN-8 step 3); null if the endpoint has none.</summary>
    public object? PathResource { get; set; }

    /// <summary>True when the request pipeline answered with a 404 or 403 at GEN-8 steps 3–5.</summary>
    public bool AccessDenied { get; set; }

    public T Resource<T>() where T : class =>
        PathResource as T ?? throw new InvalidOperationException($"The endpoint declares no {typeof(T).Name} resource.");
}
