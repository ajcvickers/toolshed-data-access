using Npgsql;
using Toolshed.Api.Features.Members;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Ledger;

public static class LedgerEndpoints
{
    private const int MaxStatementDays = 366;

    public static void MapLedger(this RouteGroupBuilder api)
    {
        api.MapPost("/members/{id}/payments", PayAsync);
        api.MapPost("/ledger-entries/{id}/waive", WaiveAsync);
        api.MapGet("/members/{id}/statement", StatementAsync);
    }

    private sealed record StatementEntry(
        string Id,
        string MemberId,
        string Type,
        long AmountCents,
        DateTimeOffset PostedAt,
        string? LoanId,
        string? ReservationId,
        string? WaivesEntryId,
        long BalanceAfterCents);

    private sealed record StatementResponse(long OpeningBalanceCents, IReadOnlyList<StatementEntry> Entries, long ClosingBalanceCents);

    /// <summary>LED-4: payments, with Idempotency-Key support.</summary>
    private static async Task<IResult> PayAsync(HttpContext http, Idempotency idempotency, AppClock clock, string id)
    {
        var caller = http.Caller();
        var body = await RequestBody.ReadAsync(http.Request);
        return await idempotency.RunAsync(http, body, caller,
            (conn, tx) => Payments.HandleAsync(http.Request, caller, body, id, clock, conn, tx));
    }

    /// <summary>LED-5: staff waive a late or no-show fee, once.</summary>
    private static async Task<IResult> WaiveAsync(HttpContext http, NpgsqlDataSource db, AppClock clock, string id)
    {
        var caller = http.Caller();
        await using var conn = await db.OpenConnectionAsync();
        var entry = await LedgerQueries.GetAsync(conn, null, id);
        if (entry is null || caller.CannotSee(entry.MemberId)) throw Problems.NotFound();
        Guard.Role(caller, Role.Staff);
        Guard.NotSuspended(caller);

        await using var tx = await conn.BeginTransactionAsync();
        await LedgerQueries.GetAsync(conn, tx, id, forUpdate: true);
        var alreadyWaived = await conn.ScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM ledger_entries WHERE waives_entry_id = @id)", tx, ("id", id));
        if (entry.Type is not (LedgerTypes.LateFee or LedgerTypes.NoShowFee) || alreadyWaived)
            throw Problems.Conflict(ProblemTypes.InvalidState);

        var waiver = new LedgerEntryResponse(Ids.NewId(), entry.MemberId, LedgerTypes.Waiver, -entry.AmountCents,
            clock.Now, entry.LoanId, entry.ReservationId, entry.Id);
        try
        {
            await LedgerQueries.InsertAsync(conn, tx, waiver);
            await tx.CommitAsync();
        }
        catch (PostgresException ex) when (Db.IsUniqueViolation(ex))
        {
            throw Problems.Conflict(ProblemTypes.InvalidState);
        }

        return ApiResult.Created(waiver);
    }

    /// <summary>LED-6: entries posted in <c>[from, to + 1 day)</c> with running balances (owner or staff).</summary>
    private static async Task<IResult> StatementAsync(HttpContext http, NpgsqlDataSource db, string id)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginSnapshotAsync();
        await MemberVisibility.LoadAsync(conn, http.Caller(), id, tx);

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var from = query.Date("from");
        var to = query.Date("to");
        if (from is null && !query.Failed("from")) query.Error("from", "Is required.");
        if (to is null && !query.Failed("to")) query.Error("to", "Is required.");
        if (from is not null && to is not null && Dates.DaysBetween(from.Value, to.Value) is < 0 or > MaxStatementDays)
            query.Error("to", $"Must be on or after from, and at most {MaxStatementDays} days after it.");
        errors.ThrowIfAny();

        var start = StartOfDay(from!.Value);
        var end = StartOfDay(to!.Value.AddDays(1));
        var opening = await conn.ScalarAsync<long>(
            "SELECT coalesce(sum(amount_cents), 0)::bigint FROM ledger_entries WHERE member_id = @id AND posted_at < @start",
            tx, ("id", id), ("start", start));

        var entries = new List<StatementEntry>();
        var balance = opening;
        await using var reader = await conn.Sql($"""
            SELECT {LedgerQueries.Columns} FROM ledger_entries e
            WHERE e.member_id = @id AND e.posted_at >= @start AND e.posted_at < @end
            ORDER BY e.posted_at, e.id
            """, tx, ("id", id), ("start", start), ("end", end)).ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var e = LedgerQueries.Read(reader);
            balance += e.AmountCents;
            entries.Add(new StatementEntry(e.Id, e.MemberId, e.Type, e.AmountCents, e.PostedAt, e.LoanId,
                e.ReservationId, e.WaivesEntryId, balance));
        }

        return ApiResult.Ok(new StatementResponse(opening, entries, balance));
    }

    private static DateTimeOffset StartOfDay(DateOnly date) => new(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
