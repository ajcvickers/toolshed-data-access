using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Ledger;

public static class LedgerEndpoints
{
    public static void MapLedger(this IEndpointRouteBuilder app)
    {
        app.MapPost("/members/{id}/payments", PostPayment.Handle).Access(Visible.Member, Allowed.Staff).WithIdempotency();
        app.MapPost("/ledger-entries/{id}/waive", WaiveEntry.Handle).Access(Visible.LedgerEntry, Allowed.Staff);
        app.MapGet("/members/{id}/statement", GetStatement.Handle).Access(Visible.Member, Allowed.Anyone);
    }
}
