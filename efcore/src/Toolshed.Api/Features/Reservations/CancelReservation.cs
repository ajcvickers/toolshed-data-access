using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

/// <summary>RES-7: POST /reservations/{id}/cancel. The body, if any, is ignored.</summary>
public static class CancelReservation
{
    public static async Task<Reply> Handle(string id, RequestContext ctx, ToolshedDb db)
    {
        await using var transaction = await db.BeginWorkAsync();
        var reservation = (await db.LockReservationAsync(id))!;

        // Staff may cancel any reserved reservation; the owner only before its start date.
        var cancellable = reservation.Status == ReservationStatus.Reserved
                          && (ctx.Caller.IsStaff || ctx.Today < reservation.StartDate);
        if (!cancellable) return Problems.Of(ProblemType.InvalidState);

        reservation.Status = ReservationStatus.Cancelled;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Reply.Ok(ReservationDto.From(reservation));
    }
}
