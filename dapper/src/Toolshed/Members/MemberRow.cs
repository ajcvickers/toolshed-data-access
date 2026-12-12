namespace Toolshed.Members;

/// <summary>A member as read by <see cref="MemberQueries.SelectMember"/>.</summary>
public sealed class MemberRow
{
    public required string Id { get; init; }
    public required string Email { get; init; }
    public required string DisplayName { get; init; }
    public required string Role { get; init; }
    public required string Status { get; init; }
    public required bool IsBuiltinAdmin { get; init; }
    public required DateTime CreatedAt { get; init; }
    public required long BalanceCents { get; init; }
}
