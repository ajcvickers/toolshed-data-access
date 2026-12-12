using System.Text.Json;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Clock;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Errors;
using Toolshed.Infrastructure.Http;
using Toolshed.Infrastructure.Idempotency;
using Toolshed.Infrastructure.Json;
using Toolshed.Infrastructure.Paging;
using Toolshed.Reservations;
using Toolshed.Tools;

namespace Toolshed.Loans;

/// <summary>§6 over HTTP.</summary>
public static class LoansEndpoints
{
    public static IEndpointRouteBuilder MapLoans(this IEndpointRouteBuilder app)
    {
        var loans = app.MapGroup("/loans");
        loans.MapGet("", List);
        loans.MapPost("", Create).WithMetadata(Idempotent.Instance); // LOAN-3
        loans.MapGet("/{id}", GetById);
        loans.MapPost("/{id}/return", Return);
        return app;
    }

    private const string ListEndpoint = "GET /loans";

    /// <summary>
    /// LOAN-6: any role lists loans, paginated by <c>checkoutDate</c> descending, then <c>id</c>. A member-role caller only
    /// ever sees their own. <c>overdue=true</c> matches active loans past their due date; <c>false</c> is the same as absent.
    /// </summary>
    private static async Task<IResult> List(HttpContext http, RequestDb db, IClock clock, CursorCodec cursors)
    {
        var caller = http.GetCaller();

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var memberId = query.String("memberId");
        var toolId = query.String("toolId");
        var statuses = query.EnumSet("status", LoanResource.Statuses);
        var overdue = query.Boolean("overdue");
        var page = query.Page();
        errors.ThrowIfAny();

        var onlyOverdue = overdue.HasValue && overdue.Value;
        var search = new LoanSearch(
            OwnerId: caller.IsStaff ? null : caller.MemberId, memberId.Value, toolId.Value, statuses.Value, onlyOverdue);
        var filters = LoanListFilters.Of(search);
        DateOnly? afterCheckoutDate = null;
        string? afterId = null;
        if (page.Cursor is not null)
        {
            var keys = await cursors.DecodeAsync(ListEndpoint, filters, page.Cursor, http.RequestAborted);
            afterCheckoutDate = Formats.TryParseDate(keys[0], out var date) ? date : throw Problem.InvalidCursor();
            afterId = keys[1];
        }

        var connection = await db.ConnectionAsync(http.RequestAborted);
        var rows = await LoanQueries.ListAsync(
            connection, search, clock.Today, afterCheckoutDate, afterId, take: page.Limit + 1);

        return Results.Json(await Page.FromAsync(rows, page.Limit, LoanResource.From, last =>
            cursors.EncodeAsync(ListEndpoint, filters, [Formats.Date(last.CheckoutDate), last.Id], http.RequestAborted)));
    }

    /// <summary>
    /// LOAN-1, LOAN-2: staff check out a tool. A <c>reservationId</c> that is present and not <c>null</c>, of any type,
    /// selects the reservation form; otherwise it is a walk-in. The loan is created in the request's transaction, so for
    /// an idempotent request it commits together with its stored response (§7).
    /// </summary>
    private static async Task<IResult> Create(HttpContext http, RequestDb db, IClock clock)
    {
        RequestChecks.Authorize(http, Role.Staff);
        var json = await JsonBody.TryReadObjectAsync(http.Request, http.RequestAborted) ?? throw JsonBody.NotAnObject();
        var errors = new ValidationErrors();
        IdempotencyKey.AddHeaderError(http, errors); // reported with the body errors (IDEM-1)

        var loan = json.TryGetProperty("reservationId", out var reservationId) && reservationId.ValueKind != JsonValueKind.Null
            ? await CheckOutReservationAsync(http, json, errors, db, clock)
            : await WalkInAsync(http, json, errors, db, clock);

        return Results.Created($"/loans/{loan.Id}", LoanResource.From(loan));
    }

    /// <summary>
    /// The reservation form: <c>{ reservationId }</c>. A reservation that doesn't exist is a validation error; it is looked
    /// up under its row lock, the first lock of <see cref="Checkout.FromReservationAsync"/>.
    /// </summary>
    private static async Task<LoanRow> CheckOutReservationAsync(
        HttpContext http, JsonElement json, ValidationErrors errors, RequestDb db, IClock clock)
    {
        var reservationId = new BodyReader(json, errors).String("reservationId", required: true);
        if (!reservationId.HasValue)
        {
            errors.ThrowIfAny(); // a reservationId of the wrong type; an existence check needs a string
        }

        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var reservation = await ReservationQueries.FindForUpdateAsync(connection, reservationId.Value!, transaction);
        if (reservation is null)
        {
            errors.Add("reservationId", "does not exist");
        }
        errors.ThrowIfAny(); // also reports an invalid Idempotency-Key (IDEM-1)

        return await Checkout.FromReservationAsync(connection, transaction, reservation!, clock.Today, clock.UtcNow);
    }

    /// <summary>
    /// The walk-in form: <c>{ toolId, memberId, dueDate }</c>, all required, with <c>1 &lt;= dueDate − today &lt;= 14</c>.
    /// IDs that don't exist are validation errors, looked up under the booking locks (member, then tool; RES-4).
    /// </summary>
    private static async Task<LoanRow> WalkInAsync(
        HttpContext http, JsonElement json, ValidationErrors errors, RequestDb db, IClock clock)
    {
        var body = new BodyReader(json, errors);
        var toolId = body.String("toolId", required: true);
        var memberId = body.String("memberId", required: true);
        var dueDate = body.Date("dueDate", required: true);
        var today = clock.Today;
        if (dueDate.HasValue && dueDate.Value.DayNumber - today.DayNumber is < 1 or > 14)
        {
            errors.Add("dueDate", "must be 1 to 14 days after today");
        }

        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var (member, tool) = await Booking.LockAsync(connection, transaction, memberId.Value, toolId.Value);
        if (memberId.HasValue && member is null)
        {
            errors.Add("memberId", "does not exist");
        }
        if (toolId.HasValue && tool is null)
        {
            errors.Add("toolId", "does not exist");
        }
        errors.ThrowIfAny();

        return await Checkout.WalkInAsync(connection, transaction, member!, tool!, dueDate.Value, today, clock.UtcNow);
    }

    /// <summary>
    /// LOAN-4: staff return an active loan. Locks the loan, then its tool, so concurrent returns have one winner. The
    /// <c>condition</c> is validated before the loan's state is checked.
    /// </summary>
    private static async Task<IResult> Return(string id, HttpContext http, RequestDb db, IClock clock)
    {
        // Read before locking, so a slow body doesn't hold the lock; a body that is not an object fails at step 7.
        var json = await JsonBody.TryReadObjectAsync(http.Request, http.RequestAborted);

        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var loan = await RequestChecks.ResourceAsync(http,
            load: () => LoanQueries.FindForUpdateAsync(connection, id, transaction),
            owner: loan => loan.MemberId,
            minimumRole: Role.Staff);

        var errors = new ValidationErrors();
        var condition = new BodyReader(json ?? throw JsonBody.NotAnObject(), errors)
            .Enum("condition", required: true, ToolInput.Conditions);
        errors.ThrowIfAny();

        var returned = await LoanReturn.ReturnAsync(connection, transaction, loan, condition.Value!, clock.Today, clock.UtcNow);
        return Results.Json(LoanResource.From(returned));
    }

    /// <summary>LOAN-5: the owner or staff.</summary>
    private static async Task<IResult> GetById(string id, HttpContext http, RequestDb db)
    {
        var connection = await db.ConnectionAsync(http.RequestAborted);
        var loan = await RequestChecks.ResourceAsync(http,
            load: () => LoanQueries.FindAsync(connection, id),
            owner: loan => loan.MemberId);
        return Results.Json(LoanResource.From(loan));
    }

    /// <summary>
    /// The effective filters a <c>GET /loans</c> cursor is bound to (PAGE-3), with the caller's scope (a member-role caller
    /// sees only their own loans). <c>overdue=false</c> is the same as absent.
    /// </summary>
    private sealed record LoanListFilters(
        string? Scope, string? MemberId, string? ToolId, IReadOnlyList<string>? Status, bool? Overdue)
    {
        public static LoanListFilters Of(LoanSearch search) =>
            new(search.OwnerId, search.MemberId, search.ToolId, search.Statuses, search.OnlyOverdue ? true : null);
    }
}
