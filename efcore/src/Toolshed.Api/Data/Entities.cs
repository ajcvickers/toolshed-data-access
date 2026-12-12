using Toolshed.Api.Domain;

namespace Toolshed.Api.Data;

public sealed class Member : IVersioned
{
    public required string Id { get; init; }
    public required string Email { get; init; }
    /// <summary>Lower-cased email, for case-insensitive uniqueness and search (MEM-2, MEM-6).</summary>
    public required string EmailLower { get; init; }
    public required string DisplayName { get; set; }
    public required string DisplayNameLower { get; set; }
    public Role Role { get; set; }
    public MemberStatus Status { get; set; }
    /// <summary>The admin created from ADMIN_API_KEY (AUTH-2); its role and status are protected (MEM-7).</summary>
    public bool IsBuiltIn { get; init; }
    /// <summary>SHA-256 of the API key; the key itself is never stored.</summary>
    [NotVersioned]
    public required string ApiKeyHash { get; set; }
    /// <summary>Bumped (by VersionBumper) when email, displayName, role or status changes; the ETag is derived from it (ETAG-1).</summary>
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class Tool : IVersioned
{
    public required string Id { get; init; }
    public required string AssetTag { get; set; }
    public required string Name { get; set; }
    public required string NameLower { get; set; }
    public string? Description { get; set; }
    public string? DescriptionLower { get; set; }
    public ToolCategory Category { get; set; }
    public string[] Tags { get; set; } = [];
    public ToolCondition Condition { get; set; }
    public long DailyFeeCents { get; set; }
    public long DepositCents { get; set; }
    public bool Retired { get; set; }
    /// <summary>Bumped (by VersionBumper) when any resource property changes (ETAG-1).</summary>
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class Reservation
{
    public required string Id { get; init; }
    public required string ToolId { get; init; }
    public required string MemberId { get; init; }
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    /// <summary>The tool's fee when the reservation was created (FEE-1).</summary>
    public long DailyFeeCents { get; init; }
    public ReservationStatus Status { get; set; }
    public string? LoanId { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class Loan
{
    public required string Id { get; init; }
    public required string ToolId { get; init; }
    public required string MemberId { get; init; }
    public string? ReservationId { get; init; }
    public DateOnly CheckoutDate { get; init; }
    public DateOnly DueDate { get; init; }
    public DateOnly? ReturnedDate { get; set; }
    public ToolCondition? ReturnCondition { get; set; }
    public long DailyFeeCents { get; init; }
    public long DepositCents { get; init; }
    public DepositStatus DepositStatus { get; set; }
    public LoanStatus Status { get; set; }
}

public sealed class LedgerEntry
{
    public required string Id { get; init; }
    public required string MemberId { get; init; }
    public LedgerType Type { get; init; }
    public long AmountCents { get; init; }
    public DateTimeOffset PostedAt { get; init; }
    public string? LoanId { get; init; }
    public string? ReservationId { get; init; }
    public string? WaivesEntryId { get; init; }
    /// <summary>Internal: the tool a charge (or the waived charge) belongs to, for REP-1 revenue. Never exposed.</summary>
    public string? ToolId { get; init; }
}

public sealed class IdempotencyRecord
{
    public required string MemberId { get; init; }
    public required string Key { get; init; }
    public required string Fingerprint { get; set; }
    public bool Completed { get; set; }
    public int? Status { get; set; }
    public string? ContentType { get; set; }
    public byte[]? Body { get; set; }
    public string? Location { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>The single row holding the test clock's offset from real time (OPS-3).</summary>
public sealed class ClockState
{
    public int Id { get; init; } = 1;
    /// <summary>Test clock minus real time, in .NET ticks (100 ns), so a set value reads back exactly.</summary>
    public long OffsetTicks { get; set; }
}

/// <summary>A server-wide secret, created once and shared by every server process (and kept across resets).</summary>
public sealed class ServerSecret
{
    public const string CursorKey = "cursor-key";

    public required string Name { get; init; }
    public required byte[] Value { get; init; }
}
