using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Http;

namespace Toolshed.Members;

/// <summary>The member resource of §3.</summary>
public record MemberResource(
    string Id,
    string Email,
    string DisplayName,
    string Role,
    string Status,
    long BalanceCents,
    string CreatedAt)
{
    public static MemberResource From(MemberRow row) =>
        new(row.Id, row.Email, row.DisplayName, row.Role, row.Status, row.BalanceCents, Formats.Timestamp(row.CreatedAt));

    /// <summary>ETAG-1: changes with <c>email</c>, <c>displayName</c>, <c>role</c> or <c>status</c>, not with the balance.</summary>
    public static string ETagOf(MemberRow row) => ETags.Compute(row.Id, row.Email, row.DisplayName, row.Role, row.Status);
}

/// <summary>MEM-1: the create response, the only member resource that carries the API key.</summary>
public sealed record CreatedMemberResource : MemberResource
{
    public CreatedMemberResource(MemberResource member, string apiKey) : base(member) => ApiKey = apiKey;

    public string ApiKey { get; }
}
