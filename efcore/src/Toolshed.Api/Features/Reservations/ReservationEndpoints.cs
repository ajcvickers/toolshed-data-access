using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

public static class ReservationEndpoints
{
    public static void MapReservations(this IEndpointRouteBuilder app)
    {
        app.MapPost("/reservations", CreateReservation.Handle).Access(CreateReservation.MayReserve);
        app.MapGet("/reservations", ListReservations.Handle).Access(Allowed.Anyone);
        app.MapGet("/reservations/{id}", GetReservation.Handle).Access(Visible.Reservation, Allowed.Anyone);
        app.MapPost("/reservations/{id}/cancel", CancelReservation.Handle).Access(Visible.Reservation, Allowed.Anyone);
    }
}
