using Microsoft.EntityFrameworkCore;

namespace Toolshed.Api.Data;

/// <summary>
/// Row locks for state-changing transactions, taken in this order: member → tool → reservation → loan →
/// ledger entry. They are FOR NO KEY UPDATE, not FOR UPDATE: inserting a row that references a locked row
/// takes FOR KEY SHARE on it (foreign keys), which conflicts with FOR UPDATE and would let, say, a checkout
/// (tool → reservation, then a loan insert referencing the member) deadlock with a reservation (member → tool).
/// NO KEY UPDATE still serializes these locks against each other. Each returns a tracked entity with fresh
/// values, so a row must not already be tracked by the context (read earlier rows with AsNoTracking).
/// </summary>
public static class Locks
{
    public static async Task<Member?> LockMemberAsync(this ToolshedDb db, string id) =>
        (await db.Members.FromSql($"SELECT * FROM members WHERE id = {id} FOR NO KEY UPDATE").ToListAsync()).SingleOrDefault();

    public static async Task<Tool?> LockToolAsync(this ToolshedDb db, string id) =>
        (await db.Tools.FromSql($"SELECT * FROM tools WHERE id = {id} FOR NO KEY UPDATE").ToListAsync()).SingleOrDefault();

    public static async Task<Reservation?> LockReservationAsync(this ToolshedDb db, string id) =>
        (await db.Reservations.FromSql($"SELECT * FROM reservations WHERE id = {id} FOR NO KEY UPDATE").ToListAsync()).SingleOrDefault();

    public static async Task<Loan?> LockLoanAsync(this ToolshedDb db, string id) =>
        (await db.Loans.FromSql($"SELECT * FROM loans WHERE id = {id} FOR NO KEY UPDATE").ToListAsync()).SingleOrDefault();

    public static async Task<LedgerEntry?> LockLedgerEntryAsync(this ToolshedDb db, string id) =>
        (await db.LedgerEntries.FromSql($"SELECT * FROM ledger_entries WHERE id = {id} FOR NO KEY UPDATE").ToListAsync()).SingleOrDefault();
}
