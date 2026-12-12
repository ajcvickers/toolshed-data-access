using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Clock;

namespace Toolshed.Reservations;

/// <summary>
/// Runs the RES-8 expiry sweep before every authenticated request. Balances appear in every member resource, and
/// reservations, tool availability, loans, the ledger and reports all depend on expiry, so doing it here means no handler
/// can forget it. When nothing has expired it is one probe of a partial index.
/// </summary>
public sealed class ExpirySweepMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IClock clock, RequestDb db)
    {
        if (context.HasCaller())
        {
            await ExpirySweep.RunAsync(await db.ConnectionAsync(context.RequestAborted), clock.Today);
        }
        await next(context);
    }
}
