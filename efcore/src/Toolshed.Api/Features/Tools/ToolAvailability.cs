using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-8: GET /tools/{id}/availability?from=&amp;to= (any role).</summary>
public static class ToolAvailability
{
    public const int MaxRangeDays = 90;

    public sealed record BusyDto(string From, string To, string Kind);

    public sealed record AvailabilityDto(IReadOnlyList<BusyDto> Busy);

    public static async Task<Reply> Handle(string id, HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var errors = new Errors();
        var query = new QueryReader(http.Request.Query, errors);
        var from = query.Date("from");
        errors.RequireIfMissing("from", from);
        var to = query.Date("to");
        errors.RequireIfMissing("to", to);
        if (from.Ok && to.Ok && Dates.DaysBetween(from.Value, to.Value) is < 1 or > MaxRangeDays)
            errors.Add("to", "must be 1 to 90 days after from.");
        if (errors.Any) return Problems.Validation(errors);

        var busy = await BlockingIntervals.ListAsync(db, id, from.Value, to.Value, ctx.Today);
        return Reply.Ok(new AvailabilityDto(busy.Select(b => new BusyDto(Wire.Date(b.From), Wire.Date(b.To), b.Kind)).ToList()));
    }
}
