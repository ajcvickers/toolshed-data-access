using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Domain;

/// <summary>
/// The resources a path {id} can name, as a caller sees them (GEN-3, AUTH-5): another member's member, reservation,
/// loan or ledger entry is "not found" for a member-role caller. Tools are visible to everyone, retired ones too.
/// </summary>
public static class Visible
{
    public static readonly ResourceLookup Member = async (db, id, caller) =>
        caller.CanSee(id) ? await db.Members.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id) : null;

    public static readonly ResourceLookup Tool = async (db, id, _) =>
        await db.Tools.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id);

    public static readonly ResourceLookup Reservation = async (db, id, caller) =>
        await db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id) is { } r && caller.CanSee(r.MemberId)
            ? r
            : null;

    public static readonly ResourceLookup Loan = async (db, id, caller) =>
        await db.Loans.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id) is { } l && caller.CanSee(l.MemberId) ? l : null;

    public static readonly ResourceLookup LedgerEntry = async (db, id, caller) =>
        await db.LedgerEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id) is { } e && caller.CanSee(e.MemberId)
            ? e
            : null;
}
