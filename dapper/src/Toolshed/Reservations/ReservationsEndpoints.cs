using System.Text.Json;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Clock;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Errors;
using Toolshed.Infrastructure.Http;
using Toolshed.Infrastructure.Json;
using Toolshed.Infrastructure.Paging;

namespace Toolshed.Reservations;

/// <summary>§5 over HTTP.</summary>
public static class ReservationsEndpoints
{
    public static IEndpointRouteBuilder MapReservations(this IEndpointRouteBuilder app)
    {
        var reservations = app.MapGroup("/reservations");
        reservations.MapGet("", List);
        reservations.MapPost("", Create);
        reservations.MapGet("/{id}", GetById);
        reservations.MapPost("/{id}/cancel", Cancel);
        return app;
    }

    private const string ListEndpoint = "GET /reservations";

    /// <summary>
    /// RES-10: any role lists reservations, paginated by <c>startDate</c> then <c>id</c>. A member-role caller only ever
    /// sees their own, so a filter on another member, like an unknown ID, gives an empty list.
    /// </summary>
    private static async Task<IResult> List(HttpContext http, RequestDb db, CursorCodec cursors)
    {
        var caller = http.GetCaller();

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var memberId = query.String("memberId");
        var toolId = query.String("toolId");
        var statuses = query.EnumSet("status", ReservationResource.Statuses);
        var page = query.Page();
        errors.ThrowIfAny();

        var search = new ReservationSearch(
            OwnerId: caller.IsStaff ? null : caller.MemberId, memberId.Value, toolId.Value, statuses.Value);
        var filters = ReservationListFilters.Of(search);
        DateOnly? afterStartDate = null;
        string? afterId = null;
        if (page.Cursor is not null)
        {
            var keys = await cursors.DecodeAsync(ListEndpoint, filters, page.Cursor, http.RequestAborted);
            afterStartDate = Formats.TryParseDate(keys[0], out var date) ? date : throw Problem.InvalidCursor();
            afterId = keys[1];
        }

        var connection = await db.ConnectionAsync(http.RequestAborted);
        var rows = await ReservationQueries.ListAsync(connection, search, afterStartDate, afterId, take: page.Limit + 1);

        return Results.Json(await Page.FromAsync(rows, page.Limit, ReservationResource.From, last =>
            cursors.EncodeAsync(ListEndpoint, filters, [Formats.Date(last.StartDate), last.Id], http.RequestAborted)));
    }

    /// <summary>RES-1..5: any role reserves a tool; staff may book for another member.</summary>
    private static async Task<IResult> Create(HttpContext http, RequestDb db, IClock clock)
    {
        var caller = http.GetCaller();
        // Read now because step 4 depends on the body's memberId; a body that is not an object fails at step 7.
        var json = await JsonBody.TryReadObjectAsync(http.Request, http.RequestAborted);
        RequestChecks.Authorize(http, forbidden: caller.Role == Role.Member && NamesAnotherMember(json, caller));

        var errors = new ValidationErrors();
        var body = new BodyReader(json ?? throw JsonBody.NotAnObject(), errors);
        var toolId = body.String("toolId", required: true);
        var startDate = body.Date("startDate", required: true);
        var endDate = body.Date("endDate", required: true);
        var memberId = body.String("memberId", required: false);
        var today = clock.Today;
        if (startDate.HasValue && (startDate.Value < today || startDate.Value > today.AddDays(60)))
        {
            errors.Add("startDate", "must be from today to 60 days from today");
        }
        if (startDate.HasValue && endDate.HasValue && endDate.Value.DayNumber - startDate.Value.DayNumber is < 1 or > 14)
        {
            errors.Add("endDate", "must be 1 to 14 days after startDate");
        }

        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        // IDs in the body that don't exist are validation errors (GEN-8 step 7). Looking them up under the booking locks
        // means the rows can't change between this check and the business rules.
        var bookedMemberId = memberId.IsAbsentOrNull ? caller.MemberId : memberId.Value;
        var (member, tool) = await Booking.LockAsync(connection, transaction, bookedMemberId, toolId.Value);
        if (memberId.HasValue && member is null)
        {
            errors.Add("memberId", "does not exist");
        }
        if (toolId.HasValue && tool is null)
        {
            errors.Add("toolId", "does not exist");
        }
        errors.ThrowIfAny();

        var reservation = await Booking.ReserveAsync(
            connection, transaction, member!, tool!, startDate.Value, endDate.Value, today, clock.UtcNow);
        return Results.Created($"/reservations/{reservation.Id}", ReservationResource.From(reservation));
    }

    /// <summary>
    /// RES-7: the owner cancels a <c>reserved</c> reservation before its start date; staff cancel one at any date. The
    /// body is ignored (GEN-1). The row lock makes concurrent cancels (and a racing checkout) have one winner.
    /// </summary>
    private static async Task<IResult> Cancel(string id, HttpContext http, RequestDb db, IClock clock)
    {
        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var reservation = await RequestChecks.ResourceAsync(http,
            load: () => ReservationQueries.FindForUpdateAsync(connection, id, transaction),
            owner: reservation => reservation.MemberId);

        await Booking.CancelAsync(connection, transaction, reservation, http.GetCaller().IsStaff, clock.Today);
        return Results.Json(ReservationResource.From(reservation) with { Status = "cancelled" });
    }

    /// <summary>RES-9: the owner or staff.</summary>
    private static async Task<IResult> GetById(string id, HttpContext http, RequestDb db)
    {
        var connection = await db.ConnectionAsync(http.RequestAborted);
        var reservation = await RequestChecks.ResourceAsync(http,
            load: () => ReservationQueries.FindAsync(connection, id),
            owner: reservation => reservation.MemberId);
        return Results.Json(ReservationResource.From(reservation));
    }

    /// <summary>
    /// RES-1: a member-role caller may book only for themselves. Any non-null <c>memberId</c> other than their own ID,
    /// whatever its type, is forbidden.
    /// </summary>
    private static bool NamesAnotherMember(JsonElement? body, Caller caller) =>
        body is { } json
        && json.TryGetProperty("memberId", out var memberId)
        && memberId.ValueKind != JsonValueKind.Null
        && !(JsonBody.TryGetStorableString(memberId, out var named) && named == caller.MemberId);

    /// <summary>
    /// The effective filters a <c>GET /reservations</c> cursor is bound to (PAGE-3), with the caller's scope: a member-role
    /// caller sees only their own reservations, so their cursors are not interchangeable with staff ones.
    /// </summary>
    private sealed record ReservationListFilters(string? Scope, string? MemberId, string? ToolId, IReadOnlyList<string>? Status)
    {
        public static ReservationListFilters Of(ReservationSearch search) =>
            new(search.OwnerId, search.MemberId, search.ToolId, search.Statuses);
    }
}
