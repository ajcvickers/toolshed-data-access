using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Ledger;

/// <summary>LED-5: POST /ledger-entries/{id}/waive (staff) — late and no-show fees only, once per entry.</summary>
public static class WaiveEntry
{
    public static async Task<Reply> Handle(string id, RequestContext ctx, ToolshedDb db)
    {
        await using var transaction = await db.BeginWorkAsync();
        // The lock serializes concurrent waives of the same entry; the unique index is a safety net.
        var entry = (await db.LockLedgerEntryAsync(id))!;
        if (entry.Type is not (LedgerType.LateFee or LedgerType.NoShowFee)
            || await db.LedgerEntries.AnyAsync(e => e.WaivesEntryId == id))
            return Problems.Of(ProblemType.InvalidState);

        var waiver = new LedgerEntry
        {
            Id = Ids.New(),
            MemberId = entry.MemberId,
            Type = LedgerType.Waiver,
            AmountCents = -entry.AmountCents,
            PostedAt = ctx.Now,
            LoanId = entry.LoanId,
            ReservationId = entry.ReservationId,
            WaivesEntryId = entry.Id,
            ToolId = entry.ToolId,
        };
        db.LedgerEntries.Add(waiver);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException e) when (DbErrors.IsUniqueViolation(e, "ux_ledger_entries_waives_entry_id"))
        {
            return Problems.Of(ProblemType.InvalidState);
        }
        await transaction.CommitAsync();
        return Reply.Created(LedgerEntryDto.From(waiver));
    }
}
