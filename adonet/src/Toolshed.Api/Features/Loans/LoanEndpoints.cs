using Npgsql;
using Toolshed.Api.Features.Ledger;
using Toolshed.Api.Features.Tools;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

public static class LoanEndpoints
{
    private static readonly SortSpec ListSort = new("l.checkout_date", "date", Descending: true, IdSql: "l.id");

    public static void MapLoans(this RouteGroupBuilder api)
    {
        api.MapPost("/loans", CheckoutAsync);
        api.MapGet("/loans", ListAsync);
        api.MapGet("/loans/{id}", GetAsync);
        api.MapPost("/loans/{id}/return", ReturnAsync);
    }

    /// <summary>LOAN-1..3: checkout, with Idempotency-Key support.</summary>
    private static async Task<IResult> CheckoutAsync(HttpContext http, Idempotency idempotency, AppClock clock)
    {
        var caller = http.Caller();
        var body = await RequestBody.ReadAsync(http.Request);
        return await idempotency.RunAsync(http, body, caller,
            (conn, tx) => Checkout.HandleAsync(http.Request, caller, body, clock, conn, tx));
    }

    /// <summary>LOAN-5: the owner or staff.</summary>
    private static async Task<IResult> GetAsync(HttpContext http, NpgsqlDataSource db, string id)
    {
        await using var conn = await db.OpenConnectionAsync();
        return ApiResult.Ok(await LoanQueries.LoadVisibleAsync(conn, http.Caller(), id));
    }

    /// <summary>LOAN-6: like RES-10, a member-role caller only ever sees their own loans.</summary>
    private static async Task<IResult> ListAsync(HttpContext http, NpgsqlDataSource db, Pager pager, AppClock clock)
    {
        var caller = http.Caller();
        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var memberId = query.Single("memberId");
        var toolId = query.Single("toolId");
        var statuses = query.RepeatableEnum("status", LoanStatuses.All);
        var overdue = query.Boolean("overdue") ?? false;
        var limit = query.Limit();
        var cursor = query.Cursor();
        errors.ThrowIfAny();

        var where = new List<string>();
        if (caller.Role == Role.Member) where.Add("l.member_id = @callerId");
        if (memberId is not null) where.Add("l.member_id = @memberId");
        if (toolId is not null) where.Add("l.tool_id = @toolId");
        if (statuses.Count > 0) where.Add("l.status = ANY(@statuses)");
        if (overdue) where.Add("l.status = 'active' AND l.due_date < @today");
        var filters = new FilterKey()
            .Add("memberId", memberId)
            .Add("toolId", toolId)
            .AddSet("status", statuses)
            .Add("overdue", overdue ? "true" : null);

        await using var conn = await db.OpenConnectionAsync();
        var page = await pager.FetchAsync(conn, new PageRequest("loans", filters, ListSort, limit, cursor),
            LoanQueries.Columns, LoanQueries.From, where,
            [("callerId", caller.Id), ("memberId", memberId), ("toolId", toolId), ("statuses", statuses.ToArray()),
             ("today", clock.Today)],
            LoanQueries.Read);
        return ApiResult.Ok(page);
    }

    /// <summary>LOAN-4: staff take a tool back, setting its condition, releasing or forfeiting the deposit and charging lateness.</summary>
    private static async Task<IResult> ReturnAsync(HttpContext http, NpgsqlDataSource db, AppClock clock, string id)
    {
        var caller = http.Caller();
        await using var conn = await db.OpenConnectionAsync();
        await LoanQueries.LoadVisibleAsync(conn, caller, id);
        Guard.Role(caller, Role.Staff);
        Guard.NotSuspended(caller);

        var errors = new ValidationErrors();
        var condition = (await RequestBody.ReadAsync(http.Request)).Reader(errors).RequiredEnum("condition", Conditions.All);
        errors.ThrowIfAny();

        await using var tx = await conn.BeginTransactionAsync();
        var loan = await LoanQueries.LockAsync(conn, tx, id);
        var tool = (await ToolQueries.GetAsync(conn, tx, loan.ToolId, forUpdate: true))!;
        if (loan.Status != LoanStatuses.Active) throw Problems.Conflict(ProblemTypes.InvalidState);

        var today = clock.Today;
        await LoanQueries.MarkReturnedAsync(conn, tx, id, today, condition!,
            condition == Conditions.Broken ? DepositStatuses.Forfeited : DepositStatuses.Released);
        if (tool.Fields.Condition != condition)
            await ToolQueries.SetConditionAsync(conn, tx, tool.Id, condition!);
        await LedgerPosting.PostChargeAsync(conn, tx, loan.MemberId, LedgerTypes.LateFee,
            Fees.Late(loan.DailyFeeCents, loan.DueDate, today), clock.Now, loan.Id, loan.ReservationId);

        var returned = (await LoanQueries.GetAsync(conn, tx, id))!;
        await tx.CommitAsync();
        return ApiResult.Ok(returned);
    }
}
