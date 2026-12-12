using Toolshed.Infrastructure;
using System.Data;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Clock;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Http;
using Toolshed.Infrastructure.Idempotency;
using Toolshed.Infrastructure.Json;
using Toolshed.Infrastructure.Paging;
using Toolshed.Members;

namespace Toolshed.Ledger;

/// <summary>§10 over HTTP: payments, statements and waivers.</summary>
public static class LedgerEndpoints
{
    public static IEndpointRouteBuilder MapLedger(this IEndpointRouteBuilder app)
    {
        app.MapPost("/members/{id}/payments", Pay).WithMetadata(Idempotent.Instance); // LED-4
        app.MapGet("/members/{id}/statement", GetStatement);
        app.MapPost("/ledger-entries/{id}/waive", Waive);
        return app;
    }

    /// <summary>LED-5: staff waive a late or no-show fee. The body is ignored (GEN-1).</summary>
    private static async Task<IResult> Waive(string id, HttpContext http, RequestDb db, IClock clock, AuditLog audit)
    {
        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var entry = await RequestChecks.ResourceAsync(http,
            load: () => LedgerQueries.FindForUpdateAsync(connection, id, transaction),
            owner: entry => entry.MemberId,
            minimumRole: Role.Staff);

        var waiver = await LedgerPostings.WaiveAsync(connection, transaction, entry, clock.UtcNow);
        audit.Record(http, db, "waiver", entry.MemberId, $"{entry.Type} {entry.Id} of {entry.AmountCents} cents");
        return Results.Json(LedgerEntryResource.From(waiver), statusCode: 201);
    }

    /// <summary>LED-4: staff record a payment. 201 without <c>Location</c>.</summary>
    private static async Task<IResult> Pay(string id, HttpContext http, RequestDb db, IClock clock, AuditLog audit)
    {
        // Read before the transaction, so a slow body holds no connection; a bad body fails only at step 7.
        var json = await JsonBody.TryReadObjectAsync(http.Request, http.RequestAborted);
        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var member = await RequestChecks.ResourceAsync(http,
            load: () => MemberQueries.FindAsync(connection, id, transaction),
            owner: member => member.Id,
            minimumRole: Role.Staff);

        var errors = new ValidationErrors();
        IdempotencyKey.AddHeaderError(http, errors); // reported with the body errors (IDEM-1)
        var amount = new BodyReader(json ?? throw JsonBody.NotAnObject(), errors).Integer("amountCents", required: true, min: 1, max: 10_000_000);
        errors.ThrowIfAny();

        var payment = await LedgerPostings.PayAsync(connection, transaction, member.Id, amount.Value, clock.UtcNow);
        audit.Record(http, db, "payment", member.Id, $"{amount.Value} cents");
        return Results.Json(LedgerEntryResource.From(payment), statusCode: 201);
    }

    /// <summary>LED-6: the owner or staff read a member's statement for <c>from</c>..<c>to</c> (at most 366 days).</summary>
    private static async Task<IResult> GetStatement(string id, HttpContext http, RequestDb db)
    {
        var connection = await db.ConnectionAsync(http.RequestAborted);
        var member = await RequestChecks.ResourceAsync(http,
            load: () => MemberQueries.FindAsync(connection, id),
            owner: member => member.Id);

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var from = query.Date("from");
        var to = query.Date("to");
        if (from.State == FieldState.Absent) errors.Add("from", "is required");
        if (to.State == FieldState.Absent) errors.Add("to", "is required");
        if (from.HasValue && to.HasValue && to.Value.DayNumber - from.Value.DayNumber is < 0 or > 366)
        {
            errors.Add("to", "must be 0 to 366 days after from");
        }
        errors.ThrowIfAny();

        // One snapshot, so the opening balance, the entries and the running balances agree.
        var (snapshot, transaction) = await db.BeginAsync(http.RequestAborted, IsolationLevel.RepeatableRead);
        var statement = await Statement.ReadAsync(snapshot, transaction, member.Id, from.Value, to.Value);
        return Results.Json(new
        {
            openingBalanceCents = statement.OpeningBalanceCents,
            entries = statement.Entries,
            closingBalanceCents = statement.ClosingBalanceCents,
        });
    }
}
