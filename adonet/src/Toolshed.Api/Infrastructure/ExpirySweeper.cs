using Npgsql;
using Toolshed.Api.Features.Ledger;
using Toolshed.Api.Features.Reservations;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Lazy reservation expiry (RES-8). Before any authenticated request is handled, reservations still
/// <c>reserved</c> after their start date become <c>expired</c> and get their no-show fee, so every read and
/// rule sees the state as of the current clock. A reservation can only newly expire when the date changes, so
/// the sweep runs at most once per day (and again after the clock is set or the data is reset).
/// </summary>
public sealed class ExpirySweeper
{
    private const long LockKey = 7102;
    private const long NeverSwept = long.MinValue;

    private readonly NpgsqlDataSource _dataSource;
    private readonly AppClock _clock;
    private long _lastSweptDay = NeverSwept;

    public ExpirySweeper(NpgsqlDataSource dataSource, AppClock clock)
    {
        _dataSource = dataSource;
        _clock = clock;
        clock.Changed += Invalidate;
    }

    public void Invalidate() => Interlocked.Exchange(ref _lastSweptDay, NeverSwept);

    public async Task EnsureSweptAsync(CancellationToken ct)
    {
        // Sweep for the date read here, and remember that date: if the clock crosses midnight mid-sweep, the next
        // request sees a different day and sweeps again.
        var today = _clock.Today;
        if (Interlocked.Read(ref _lastSweptDay) == today.DayNumber) return;

        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // One sweep at a time: concurrent sweeps would otherwise lock overlapping sets of rows in different orders.
        await conn.ExecAsync("SELECT pg_advisory_xact_lock(@key)", tx, ("key", LockKey));

        var expired = await ReservationQueries.ExpireDueAsync(conn, tx, today, ct);

        foreach (var (id, memberId, start, fee) in expired)
        {
            var postedAt = new DateTimeOffset(start.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            await LedgerPosting.PostChargeAsync(conn, tx, memberId, LedgerTypes.NoShowFee, fee, postedAt, null, id);
        }

        await tx.CommitAsync(ct);
        Interlocked.Exchange(ref _lastSweptDay, today.DayNumber);
    }
}
