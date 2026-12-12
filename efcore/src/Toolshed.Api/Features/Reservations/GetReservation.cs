using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

/// <summary>RES-9: GET /reservations/{id} (the owner or staff).</summary>
public static class GetReservation
{
    public static Reply Handle(RequestContext ctx) => Reply.Ok(ReservationDto.From(ctx.Resource<Reservation>()));
}
