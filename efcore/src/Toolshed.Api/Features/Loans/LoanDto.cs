using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

public sealed record ToolSummary(string Id, string AssetTag, string Name);

public sealed record MemberSummary(string Id, string DisplayName);

public sealed record LoanDto(
    string Id, ToolSummary Tool, MemberSummary Member, string? ReservationId, string CheckoutDate, string DueDate,
    string? ReturnedDate, string? ReturnCondition, long DailyFeeCents, long DepositCents, string DepositStatus,
    string Status);

public static class LoanQueries
{
    /// <summary>Builds loan resources, in the given order, with the tool and member summaries' current values.</summary>
    public static async Task<List<LoanDto>> ToDtosAsync(ToolshedDb db, IReadOnlyList<Loan> loans)
    {
        var toolIds = loans.Select(l => l.ToolId).Distinct().ToList();
        var memberIds = loans.Select(l => l.MemberId).Distinct().ToList();
        var tools = await db.Tools.AsNoTracking().Where(t => toolIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => new ToolSummary(t.Id, t.AssetTag, t.Name));
        var members = await db.Members.AsNoTracking().Where(m => memberIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => new MemberSummary(m.Id, m.DisplayName));

        return loans.Select(l => new LoanDto(
            l.Id,
            tools[l.ToolId],
            members[l.MemberId],
            l.ReservationId,
            Wire.Date(l.CheckoutDate),
            Wire.Date(l.DueDate),
            l.ReturnedDate is { } returned ? Wire.Date(returned) : null,
            l.ReturnCondition is { } condition ? WireEnum.Name(condition) : null,
            l.DailyFeeCents,
            l.DepositCents,
            WireEnum.Name(l.DepositStatus),
            WireEnum.Name(l.Status))).ToList();
    }

    public static async Task<LoanDto> ToDtoAsync(ToolshedDb db, Loan loan) => (await ToDtosAsync(db, [loan]))[0];
}
