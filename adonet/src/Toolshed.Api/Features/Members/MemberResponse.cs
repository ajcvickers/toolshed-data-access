namespace Toolshed.Api.Features.Members;

/// <summary>The member resource (§3).</summary>
public record MemberResponse(
    string Id,
    string Email,
    string DisplayName,
    string Role,
    string Status,
    long BalanceCents,
    DateTimeOffset CreatedAt);

/// <summary>MEM-1: the create response is the only one that carries the API key.</summary>
public sealed record CreatedMemberResponse(
    string Id,
    string Email,
    string DisplayName,
    string Role,
    string Status,
    long BalanceCents,
    DateTimeOffset CreatedAt,
    string ApiKey);
