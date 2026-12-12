using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>A member with its balance (LED-3), computed from the ledger.</summary>
public sealed record MemberRow(Member Member, long Balance);

public sealed record MemberDto(
    string Id, string Email, string DisplayName, string Role, string Status, long BalanceCents, string CreatedAt)
{
    public static MemberDto From(MemberRow row) => new(
        row.Member.Id,
        row.Member.Email,
        row.Member.DisplayName,
        WireEnum.Name(row.Member.Role),
        WireEnum.Name(row.Member.Status),
        row.Balance,
        Wire.Timestamp(row.Member.CreatedAt));
}

public static class MemberQueries
{
    /// <summary>Projects members with their balance. Filter and order the members before calling this.</summary>
    public static IQueryable<MemberRow> WithBalance(this IQueryable<Member> members, ToolshedDb db) =>
        members.Select(m => new MemberRow(
            m,
            db.LedgerEntries.Where(e => e.MemberId == m.Id).Sum(e => (long?)e.AmountCents) ?? 0));
}
