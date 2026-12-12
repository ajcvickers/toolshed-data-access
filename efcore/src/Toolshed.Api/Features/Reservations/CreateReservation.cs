using System.Text.Json;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

/// <summary>RES-1..RES-5: POST /reservations (any role).</summary>
public static class CreateReservation
{
    public const int MaxDaysAhead = 60;
    public const int MaxLengthDays = 14;

    /// <summary>
    /// RES-1 (GEN-8 step 4): a member-role caller naming anyone else in memberId (any non-null value that isn't their
    /// own id, of any type) is forbidden, before the id is checked for existence.
    /// </summary>
    public static async ValueTask<bool> MayReserve(AccessContext access) =>
        access.Caller.IsStaff
        || (await access.BodyAsync()).Get("memberId") is not { ValueKind: not JsonValueKind.Null } memberId
        || (memberId.ValueKind == JsonValueKind.String && memberId.GetString() == access.Caller.Id);

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var caller = ctx.Caller;
        var body = await JsonBody.ReadAsync(http);
        if (!body.IsObject) return Problems.InvalidBody();

        var errors = new Errors();
        var toolId = body.String("toolId", errors);
        errors.RequireIfMissing("toolId", toolId);
        var memberId = body.String("memberId", errors);
        var start = body.Date("startDate", errors);
        errors.RequireIfMissing("startDate", start);
        var end = body.Date("endDate", errors);
        errors.RequireIfMissing("endDate", end);

        var today = ctx.Today;
        if (start.Ok && (start.Value < today || start.Value > today.AddDays(MaxDaysAhead)))
            errors.Add("startDate", "must be between today and 60 days from today.");
        if (start.Ok && end.Ok && Dates.DaysBetween(start.Value, end.Value) is < 1 or > MaxLengthDays)
            errors.Add("endDate", "must be 1 to 14 days after startDate.");

        await using var transaction = await db.BeginWorkAsync();
        // Lock order: member, then tool (see Locks).
        Member? member = null;
        if (memberId.Missing || memberId.Ok)
        {
            member = await db.LockMemberAsync(memberId.Ok ? memberId.Value : caller.Id);
            if (member is null) errors.Add("memberId", "does not exist.");
        }
        Tool? tool = null;
        if (toolId.Ok)
        {
            tool = await db.LockToolAsync(toolId.Value);
            if (tool is null) errors.Add("toolId", "does not exist.");
        }
        if (errors.Any) return Problems.Validation(errors);

        if (tool!.Retired || tool.Condition == ToolCondition.Broken) return Problems.Of(ProblemType.ToolUnavailable);
        if (await BookingRules.CheckAsync(db, member!, tool.Id, start.Value, end.Value, today) is { } broken)
            return Problems.Of(broken);

        var reservation = new Reservation
        {
            Id = Ids.New(),
            ToolId = tool.Id,
            MemberId = member!.Id,
            StartDate = start.Value,
            EndDate = end.Value,
            DailyFeeCents = tool.DailyFeeCents,
            Status = ReservationStatus.Reserved,
            CreatedAt = ctx.Now,
        };
        db.Reservations.Add(reservation);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Reply.Created(ReservationDto.From(reservation), location: $"/reservations/{reservation.Id}");
    }
}
