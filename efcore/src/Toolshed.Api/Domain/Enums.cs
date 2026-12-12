using System.Text.Json.Serialization;

namespace Toolshed.Api.Domain;

// Each enum member carries its exact spec string; WireEnum reads and writes these (GEN-13: case-sensitive).

/// <summary>Ordered so that a higher role can do everything a lower one can (AUTH-3).</summary>
public enum Role
{
    [JsonStringEnumMemberName("member")] Member,
    [JsonStringEnumMemberName("staff")] Staff,
    [JsonStringEnumMemberName("admin")] Admin,
}

public enum MemberStatus
{
    [JsonStringEnumMemberName("active")] Active,
    [JsonStringEnumMemberName("suspended")] Suspended,
}

public enum ToolCategory
{
    [JsonStringEnumMemberName("hand-tools")] HandTools,
    [JsonStringEnumMemberName("power-tools")] PowerTools,
    [JsonStringEnumMemberName("garden")] Garden,
    [JsonStringEnumMemberName("ladders")] Ladders,
    [JsonStringEnumMemberName("cleaning")] Cleaning,
    [JsonStringEnumMemberName("automotive")] Automotive,
    [JsonStringEnumMemberName("other")] Other,
}

public enum ToolCondition
{
    [JsonStringEnumMemberName("new")] New,
    [JsonStringEnumMemberName("good")] Good,
    [JsonStringEnumMemberName("worn")] Worn,
    [JsonStringEnumMemberName("broken")] Broken,
}

public enum ReservationStatus
{
    [JsonStringEnumMemberName("reserved")] Reserved,
    [JsonStringEnumMemberName("checked-out")] CheckedOut,
    [JsonStringEnumMemberName("cancelled")] Cancelled,
    [JsonStringEnumMemberName("expired")] Expired,
}

public enum LoanStatus
{
    [JsonStringEnumMemberName("active")] Active,
    [JsonStringEnumMemberName("returned")] Returned,
}

public enum DepositStatus
{
    [JsonStringEnumMemberName("held")] Held,
    [JsonStringEnumMemberName("released")] Released,
    [JsonStringEnumMemberName("forfeited")] Forfeited,
}

public enum LedgerType
{
    [JsonStringEnumMemberName("rental-fee")] RentalFee,
    [JsonStringEnumMemberName("late-fee")] LateFee,
    [JsonStringEnumMemberName("no-show-fee")] NoShowFee,
    [JsonStringEnumMemberName("payment")] Payment,
    [JsonStringEnumMemberName("waiver")] Waiver,
}
