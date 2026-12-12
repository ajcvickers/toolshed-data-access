using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

/// <summary>LOAN-1..LOAN-3: POST /loans (staff) — checkout of a reservation, or a walk-in loan.</summary>
public static class CreateLoan
{
    public const int MaxWalkInDays = 14;

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var body = await JsonBody.ReadAsync(http);
        if (!body.IsObject) return Problems.InvalidBody();

        // Any non-null reservationId, of any type, selects the reservation form.
        return body.Get("reservationId") is { ValueKind: not JsonValueKind.Null }
            ? await CheckOutReservation(body, ctx, db)
            : await WalkIn(body, ctx, db);
    }

    private static async Task<Reply> CheckOutReservation(JsonBody body, RequestContext ctx, ToolshedDb db)
    {
        var errors = new Errors();
        var reservationId = body.String("reservationId", errors);
        Reservation? found = null;
        if (reservationId.Ok)
        {
            found = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == reservationId.Value);
            if (found is null) errors.Add("reservationId", "does not exist.");
        }
        if (errors.Any) return Problems.Validation(errors);

        await using var transaction = await db.BeginWorkAsync();
        // Lock order: tool, then reservation.
        var tool = (await db.LockToolAsync(found!.ToolId))!;
        var reservation = (await db.LockReservationAsync(found.Id))!;

        if (reservation.Status != ReservationStatus.Reserved || reservation.StartDate != ctx.Today)
            return Problems.Of(ProblemType.InvalidState);
        if (tool.Condition == ToolCondition.Broken || await HasActiveLoan(db, tool.Id))
            return Problems.Of(ProblemType.ToolUnavailable);

        var loan = NewLoan(tool, reservation.MemberId, reservation.Id, ctx.Today, reservation.EndDate, reservation.DailyFeeCents);
        reservation.Status = ReservationStatus.CheckedOut;
        reservation.LoanId = loan.Id;
        return await SaveCheckout(db, transaction, loan, ctx.Now);
    }

    private static async Task<Reply> WalkIn(JsonBody body, RequestContext ctx, ToolshedDb db)
    {
        var errors = new Errors();
        var toolId = body.String("toolId", errors);
        errors.RequireIfMissing("toolId", toolId);
        var memberId = body.String("memberId", errors);
        errors.RequireIfMissing("memberId", memberId);
        var dueDate = body.Date("dueDate", errors);
        errors.RequireIfMissing("dueDate", dueDate);
        if (dueDate.Ok && Dates.DaysBetween(ctx.Today, dueDate.Value) is < 1 or > MaxWalkInDays)
            errors.Add("dueDate", "must be 1 to 14 days after today.");

        await using var transaction = await db.BeginWorkAsync();
        // Lock order: member, then tool.
        Member? member = null;
        if (memberId.Ok)
        {
            member = await db.LockMemberAsync(memberId.Value);
            if (member is null) errors.Add("memberId", "does not exist.");
        }
        Tool? tool = null;
        if (toolId.Ok)
        {
            tool = await db.LockToolAsync(toolId.Value);
            if (tool is null) errors.Add("toolId", "does not exist.");
        }
        if (errors.Any) return Problems.Validation(errors);

        // RES-3 rule 1, extended to a tool that is already on loan.
        if (tool!.Retired || tool.Condition == ToolCondition.Broken || await HasActiveLoan(db, tool.Id))
            return Problems.Of(ProblemType.ToolUnavailable);
        if (await BookingRules.CheckAsync(db, member!, tool.Id, ctx.Today, dueDate.Value, ctx.Today) is { } broken)
            return Problems.Of(broken);

        // FEE-1: a walk-in uses the tool's fee at checkout.
        var loan = NewLoan(tool, member!.Id, reservationId: null, ctx.Today, dueDate.Value, tool.DailyFeeCents);
        return await SaveCheckout(db, transaction, loan, ctx.Now);
    }

    private static Task<bool> HasActiveLoan(ToolshedDb db, string toolId) =>
        db.Loans.AnyAsync(l => l.ToolId == toolId && l.Status == LoanStatus.Active);

    private static Loan NewLoan(Tool tool, string memberId, string? reservationId, DateOnly today, DateOnly dueDate,
        long dailyFeeCents) => new()
    {
        Id = Ids.New(),
        ToolId = tool.Id,
        MemberId = memberId,
        ReservationId = reservationId,
        CheckoutDate = today,
        DueDate = dueDate,
        DailyFeeCents = dailyFeeCents,
        DepositCents = tool.DepositCents,
        DepositStatus = DepositStatus.Held,
        Status = LoanStatus.Active,
    };

    /// <summary>LOAN-2: the loan, its rental fee and the reservation update commit together or not at all.</summary>
    private static async Task<Reply> SaveCheckout(ToolshedDb db, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        Loan loan, DateTimeOffset now)
    {
        db.Loans.Add(loan);
        var rental = LedgerPosting.Charge(LedgerType.RentalFee, Fees.Rental(loan.DailyFeeCents, loan.CheckoutDate, loan.DueDate),
            loan.MemberId, now, loan.Id, loan.ReservationId, loan.ToolId);
        if (rental is not null) db.LedgerEntries.Add(rental);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Reply.Created(await LoanQueries.ToDtoAsync(db, loan), location: $"/loans/{loan.Id}");
    }
}
