using System.Text.Json;
using Npgsql;
using Toolshed.Api.Features.Ledger;
using Toolshed.Api.Features.Members;
using Toolshed.Api.Features.Reservations;
using Toolshed.Api.Features.Tools;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

/// <summary>
/// LOAN-1, LOAN-2: staff check a tool out, either against a reservation that starts today or as a walk-in.
/// The loan, its rental fee and (for reservations) the reservation update commit together.
/// </summary>
public static class Checkout
{
    private const int MaxWalkInDays = 14;

    /// <summary>Handles POST /loans after authentication. Runs in the transaction <see cref="Idempotency"/> gives it, and returns the result for storage.</summary>
    public static async Task<ApiResult> HandleAsync(
        HttpRequest request, Caller caller, RequestBody body, AppClock clock, NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        Guard.Role(caller, Role.Staff);
        Guard.NotSuspended(caller);

        var errors = new ValidationErrors();
        IdempotencyKey.AddErrorIfInvalid(request, errors);
        var reader = body.Reader(errors);
        var loan = reader.Raw("reservationId") is { ValueKind: not JsonValueKind.Null }
            ? await FromReservationAsync(conn, tx, clock, reader, errors)
            : await WalkInAsync(conn, tx, clock, reader, errors);
        return ApiResult.Created(loan, $"/loans/{loan.Id}");
    }

    private static async Task<LoanResponse> FromReservationAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, AppClock clock, BodyReader body, ValidationErrors errors)
    {
        var reservationId = body.RequiredString("reservationId");
        if (reservationId is not null && await ReservationQueries.GetAsync(conn, tx, reservationId) is null)
            body.Error("reservationId", "No such reservation.");
        errors.ThrowIfAny();

        var reservation = (await ReservationQueries.GetAsync(conn, tx, reservationId!, forUpdate: true))!;
        var tool = (await ToolQueries.GetAsync(conn, tx, reservation.ToolId, forUpdate: true))!;
        var today = clock.Today;
        if (reservation.Status != ReservationStatuses.Reserved || reservation.StartDate != today)
            throw Problems.Conflict(ProblemTypes.InvalidState);
        if (tool.Fields.Condition == Conditions.Broken || await ReservationRules.HasActiveLoanAsync(conn, tx, tool.Id))
            throw Problems.Conflict(ProblemTypes.ToolUnavailable);

        var loanId = await CreateLoanAsync(conn, tx, clock, tool, reservation.MemberId, reservation.Id,
            reservation.EndDate, reservation.DailyFeeCents);
        await ReservationQueries.MarkCheckedOutAsync(conn, tx, reservation.Id, loanId);
        var loan = (await LoanQueries.GetAsync(conn, tx, loanId))!;
        return loan;
    }

    private static async Task<LoanResponse> WalkInAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, AppClock clock, BodyReader body, ValidationErrors errors)
    {
        var toolId = body.RequiredString("toolId");
        var memberId = body.RequiredString("memberId");
        var dueDate = body.RequiredDate("dueDate");
        var today = clock.Today;
        if (dueDate is not null && Dates.DaysBetween(today, dueDate.Value) is < 1 or > MaxWalkInDays)
            body.Error("dueDate", $"Must be 1 to {MaxWalkInDays} days from today.");

        if (toolId is not null && await ToolQueries.GetAsync(conn, tx, toolId) is null)
            body.Error("toolId", "No such tool.");
        if (memberId is not null && await MemberQueries.GetAsync(conn, tx, memberId) is null)
            body.Error("memberId", "No such member.");
        errors.ThrowIfAny();

        var member = (await MemberQueries.GetAsync(conn, tx, memberId!, forUpdate: true))!;
        var tool = (await ToolQueries.GetAsync(conn, tx, toolId!, forUpdate: true))!;
        await ReservationRules.CheckBookingAsync(conn, tx, member, tool, today, dueDate!.Value, today, walkIn: true);

        var loanId = await CreateLoanAsync(conn, tx, clock, tool, member.Id, null, dueDate.Value, tool.Fields.DailyFeeCents);
        var loan = (await LoanQueries.GetAsync(conn, tx, loanId))!;
        return loan;
    }

    /// <summary>LOAN-2: inserts the active loan and posts its rental fee.</summary>
    private static async Task<string> CreateLoanAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, AppClock clock, ToolRow tool, string memberId,
        string? reservationId, DateOnly dueDate, long dailyFeeCents)
    {
        var id = Ids.NewId();
        var today = clock.Today;
        await LoanQueries.InsertAsync(conn, tx, id, tool.Id, memberId, reservationId, today, dueDate, dailyFeeCents,
            tool.Fields.DepositCents);
        await LedgerPosting.PostChargeAsync(conn, tx, memberId, LedgerTypes.RentalFee,
            Fees.Rental(dailyFeeCents, today, dueDate), clock.Now, id, reservationId);
        return id;
    }
}
