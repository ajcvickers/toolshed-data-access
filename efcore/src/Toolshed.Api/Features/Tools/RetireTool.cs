using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-5: DELETE /tools/{id} (staff) with If-Match retires the tool.</summary>
public static class RetireTool
{
    public static async Task<Reply> Handle(string id, HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        await using var transaction = await db.BeginWorkAsync();
        var tool = (await db.LockToolAsync(id))!;
        if (Preconditions.CheckIfMatch(http.Request, ETags.For(tool.Id, tool.Version)) is { } failed) return failed;

        var inUse = await db.Reservations.AnyAsync(r => r.ToolId == id && r.Status == ReservationStatus.Reserved)
                    || await db.Loans.AnyAsync(l => l.ToolId == id && l.Status == LoanStatus.Active);
        if (inUse) return Problems.Of(ProblemType.ToolInUse);

        tool.Retired = true;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return Reply.NoContent();
    }
}
