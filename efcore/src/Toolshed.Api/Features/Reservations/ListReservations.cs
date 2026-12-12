using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

/// <summary>RES-10: GET /reservations (any role), paginated, sorted by startDate then id.</summary>
public static class ListReservations
{
    private const string Endpoint = "reservations";
    private static readonly KeysetOrder<Reservation> Order = KeysetOrder<Reservation>.By(r => r.StartDate, KeyCodecs.Date);

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db, CursorCodec cursors)
    {
        var errors = new Errors();
        var query = new QueryReader(http.Request.Query, errors);
        var memberId = query.Single("memberId");
        var toolId = query.Single("toolId");
        var statuses = query.EnumSet<ReservationStatus>("status");
        var page = PageRequest.Read(query);
        if (errors.Any) return Problems.Validation(errors);

        var filterKey = new FilterKey()
            .Add("memberId", memberId.Ok ? memberId.Value : null)
            .Add("toolId", toolId.Ok ? toolId.Value : null)
            .AddSet("status", statuses.Select(WireEnum.Name))
            .ToString();

        var reservations = db.Reservations.AsNoTracking();
        // A member-role caller only ever sees their own reservations (RES-10).
        if (!ctx.Caller.IsStaff)
        {
            var callerId = ctx.Caller.Id;
            reservations = reservations.Where(r => r.MemberId == callerId);
        }
        if (memberId.Ok) reservations = reservations.Where(r => r.MemberId == memberId.Value);
        if (toolId.Ok) reservations = reservations.Where(r => r.ToolId == toolId.Value);
        if (statuses.Count > 0) reservations = reservations.Where(r => statuses.Contains(r.Status));

        var pager = new Pager<Reservation>(cursors, Endpoint, filterKey, page, Order);
        if (pager.Query(reservations) is not { } pageQuery) return Problems.Of(ProblemType.InvalidCursor);
        var rows = await pageQuery.ToListAsync();
        var next = pager.NextCursor(rows);
        return Reply.Ok(new Page<ReservationDto>(rows.Select(ReservationDto.From).ToList(), next));
    }
}
