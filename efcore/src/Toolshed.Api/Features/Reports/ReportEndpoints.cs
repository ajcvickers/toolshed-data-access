using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reports;

public static class ReportEndpoints
{
    public static void MapReports(this IEndpointRouteBuilder app)
    {
        app.MapGet("/reports/utilization", UtilizationReport.Handle).Access(Allowed.Staff);
        app.MapGet("/reports/overdue", OverdueReport.Handle).Access(Allowed.Staff);
    }
}
