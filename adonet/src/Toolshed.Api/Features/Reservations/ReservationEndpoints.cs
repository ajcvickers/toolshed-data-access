using System.Text.Json;
using Npgsql;
using Toolshed.Api.Features.Members;
using Toolshed.Api.Features.Tools;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

public static class ReservationEndpoints
{
    private const int MaxDaysAhead = 60;
    private const int MaxLengthDays = 14;

    public static void MapReservations(this RouteGroupBuilder api)
    {
        api.MapPost("/reservations", CreateAsync);
        api.MapGet("/reservations", ListAsync);
        api.MapGet("/reservations/{id}", GetAsync);
        api.MapPost("/reservations/{id}/cancel", CancelAsync);
    }

    /// <summary>RES-1..5: any role books a tool, for themselves or (staff) for another member.</summary>
    private static async Task<IResult> CreateAsync(HttpContext http, NpgsqlDataSource db, AppClock clock)
    {
        var caller = http.Caller();
        var body = await RequestBody.ReadAsync(http.Request);
        if (caller.Role == Role.Member && body.TryGet("memberId", out var requested)
            && requested.ValueKind != JsonValueKind.Null
            && !(requested.ValueKind == JsonValueKind.String && requested.GetString() == caller.Id))
            throw Problems.Forbidden();
        Guard.NotSuspended(caller);

        var errors = new ValidationErrors();
        var reader = body.Reader(errors);
        var toolId = reader.RequiredString("toolId");
        var memberId = reader.OptionalString("memberId");
        var start = reader.RequiredDate("startDate");
        var end = reader.RequiredDate("endDate");
        var today = clock.Today;
        if (start is not null && (start < today || start > today.AddDays(MaxDaysAhead)))
            reader.Error("startDate", $"Must be between today and {MaxDaysAhead} days from today.");
        if (start is not null && end is not null && Dates.DaysBetween(start.Value, end.Value) is < 1 or > MaxLengthDays)
            reader.Error("endDate", $"Must be 1 to {MaxLengthDays} days after startDate.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        if (toolId is not null && await ToolQueries.GetAsync(conn, tx, toolId) is null)
            reader.Error("toolId", "No such tool.");
        if (memberId is not null && await MemberQueries.GetAsync(conn, tx, memberId) is null)
            reader.Error("memberId", "No such member.");
        errors.ThrowIfAny();

        var member = (await MemberQueries.GetAsync(conn, tx, memberId ?? caller.Id, forUpdate: true))!;
        var tool = (await ToolQueries.GetAsync(conn, tx, toolId!, forUpdate: true))!;
        await ReservationRules.CheckBookingAsync(conn, tx, member, tool, start!.Value, end!.Value, today, walkIn: false);

        var reservation = new ReservationResponse(Ids.NewId(), tool.Id, member.Id, start.Value, end.Value,
            tool.Fields.DailyFeeCents, ReservationStatuses.Reserved, clock.Now, LoanId: null);
        await ReservationQueries.InsertAsync(conn, tx, reservation);
        await tx.CommitAsync();

        return ApiResult.Created(reservation, $"/reservations/{reservation.Id}");
    }

    private static readonly SortSpec ListSort = new("r.start_date", "date", Descending: false, IdSql: "r.id");

    /// <summary>RES-10: a member-role caller only ever sees their own reservations.</summary>
    private static async Task<IResult> ListAsync(HttpContext http, NpgsqlDataSource db, Pager pager)
    {
        var caller = http.Caller();
        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var memberId = query.Single("memberId");
        var toolId = query.Single("toolId");
        var statuses = query.RepeatableEnum("status", ReservationStatuses.All);
        var limit = query.Limit();
        var cursor = query.Cursor();
        errors.ThrowIfAny();

        var where = new List<string>();
        if (caller.Role == Role.Member) where.Add("r.member_id = @callerId");
        if (memberId is not null) where.Add("r.member_id = @memberId");
        if (toolId is not null) where.Add("r.tool_id = @toolId");
        if (statuses.Count > 0) where.Add("r.status = ANY(@statuses)");
        var filters = new FilterKey().Add("memberId", memberId).Add("toolId", toolId).AddSet("status", statuses);

        await using var conn = await db.OpenConnectionAsync();
        var page = await pager.FetchAsync(conn, new PageRequest("reservations", filters, ListSort, limit, cursor),
            ReservationQueries.Columns, ReservationQueries.From, where,
            [("callerId", caller.Id), ("memberId", memberId), ("toolId", toolId), ("statuses", statuses.ToArray())],
            ReservationQueries.Read);
        return ApiResult.Ok(page);
    }

    /// <summary>RES-9: the owner or staff.</summary>
    private static async Task<IResult> GetAsync(HttpContext http, NpgsqlDataSource db, string id)
    {
        await using var conn = await db.OpenConnectionAsync();
        return ApiResult.Ok(await ReservationQueries.LoadVisibleAsync(conn, http.Caller(), id));
    }

    /// <summary>RES-7: the owner before the start date, or staff at any time, while it is reserved.</summary>
    private static async Task<IResult> CancelAsync(HttpContext http, NpgsqlDataSource db, AppClock clock, string id)
    {
        var caller = http.Caller();
        await using var conn = await db.OpenConnectionAsync();
        await ReservationQueries.LoadVisibleAsync(conn, caller, id);
        Guard.NotSuspended(caller);

        await using var tx = await conn.BeginTransactionAsync();
        var reservation = (await ReservationQueries.GetAsync(conn, tx, id, forUpdate: true))!;
        var allowed = reservation.Status == ReservationStatuses.Reserved
            && (caller.AtLeast(Role.Staff) || clock.Today < reservation.StartDate);
        if (!allowed) throw Problems.Conflict(ProblemTypes.InvalidState);

        await ReservationQueries.CancelAsync(conn, tx, id);
        var cancelled = (await ReservationQueries.GetAsync(conn, tx, id))!;
        await tx.CommitAsync();
        return ApiResult.Ok(cancelled);
    }
}
