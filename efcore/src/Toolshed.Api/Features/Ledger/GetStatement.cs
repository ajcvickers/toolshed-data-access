using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Ledger;

/// <summary>LED-6: GET /members/{id}/statement?from=&amp;to= (owner or staff).</summary>
public static class GetStatement
{
    public const int MaxRangeDays = 366;

    public sealed record StatementEntryDto(
        string Id, string MemberId, string Type, long AmountCents, string PostedAt, string? LoanId, string? ReservationId,
        string? WaivesEntryId, long BalanceAfterCents);

    public sealed record StatementDto(long OpeningBalanceCents, IReadOnlyList<StatementEntryDto> Entries, long ClosingBalanceCents);

    public static async Task<Reply> Handle(string id, HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var errors = new Errors();
        var query = new QueryReader(http.Request.Query, errors);
        var from = query.Date("from");
        errors.RequireIfMissing("from", from);
        var to = query.Date("to");
        errors.RequireIfMissing("to", to);
        if (from.Ok && to.Ok && Dates.DaysBetween(from.Value, to.Value) is < 0 or > MaxRangeDays)
            errors.Add("to", "must be on or after from, and at most 366 days after it.");
        if (errors.Any) return Problems.Validation(errors);

        // Entries posted in [from 00:00:00Z, to + 1 day 00:00:00Z).
        var start = Dates.StartOfDay(from.Value);
        var end = Dates.StartOfDay(to.Value.AddDays(1));
        var opening = await db.LedgerEntries.Where(e => e.MemberId == id && e.PostedAt < start)
            .SumAsync(e => (long?)e.AmountCents) ?? 0;
        var entries = await db.LedgerEntries.AsNoTracking()
            .Where(e => e.MemberId == id && e.PostedAt >= start && e.PostedAt < end)
            .OrderBy(e => e.PostedAt).ThenBy(e => e.Id)
            .ToListAsync();

        var balance = opening;
        var lines = new List<StatementEntryDto>(entries.Count);
        foreach (var e in entries)
        {
            balance += e.AmountCents;
            var dto = LedgerEntryDto.From(e);
            lines.Add(new StatementEntryDto(dto.Id, dto.MemberId, dto.Type, dto.AmountCents, dto.PostedAt, dto.LoanId,
                dto.ReservationId, dto.WaivesEntryId, balance));
        }
        return Reply.Ok(new StatementDto(opening, lines, balance));
    }
}
