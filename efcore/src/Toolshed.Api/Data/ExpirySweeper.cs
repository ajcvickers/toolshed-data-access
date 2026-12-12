using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Domain;
using Toolshed.Api.Features.TestHooks;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Data;

/// <summary>
/// RES-8: a reserved reservation not checked out by the end of its start date expires once today > startDate,
/// posting a no-show fee of one day's fee, dated 00:00:00Z on startDate + 1. Expiry is applied lazily, before
/// each authenticated request is handled, so every read and rule reflects the current clock.
/// </summary>
public sealed class ExpirySweeper(IServiceScopeFactory scopes) : IResetListener, IDisposable
{
    private const long AdvisoryLockKey = 727001;
    private const int NotSwept = -1;

    private readonly SemaphoreSlim _gate = new(1, 1);
    // The date (as a day number) of the last committed sweep. New reservations always start on or after
    // today, so nothing new can expire until the date changes.
    private int _sweptDay = NotSwept;

    public async Task EnsureSweptAsync(DateOnly today)
    {
        if (Volatile.Read(ref _sweptDay) == today.DayNumber) return;

        // Single-flight in process: when the date changes, one request sweeps and the others wait for it.
        await _gate.WaitAsync();
        try
        {
            if (Volatile.Read(ref _sweptDay) == today.DayNumber) return;
            await SweepAsync(today);
            Volatile.Write(ref _sweptDay, today.DayNumber);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void OnReset() => Volatile.Write(ref _sweptDay, NotSwept);

    public void Dispose() => _gate.Dispose();

    private async Task SweepAsync(DateOnly today)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ToolshedDb>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        // One sweep at a time across server processes; the row locks make each fee exactly-once regardless.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockKey})");
        var expired = await db.Reservations
            .FromSql($"SELECT * FROM reservations WHERE status = 'reserved' AND start_date < {today} ORDER BY id FOR NO KEY UPDATE")
            .ToListAsync();

        foreach (var reservation in expired)
        {
            reservation.Status = ReservationStatus.Expired;
            var fee = LedgerPosting.Charge(LedgerType.NoShowFee, Fees.NoShow(reservation.DailyFeeCents), reservation.MemberId,
                Dates.StartOfDay(reservation.StartDate.AddDays(1)), loanId: null, reservation.Id, reservation.ToolId);
            if (fee is not null) db.LedgerEntries.Add(fee);
        }
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }
}
