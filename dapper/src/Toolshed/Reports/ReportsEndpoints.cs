using System.Data;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Clock;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Http;
using Toolshed.Infrastructure.Json;
using Toolshed.Infrastructure.Paging;
using Toolshed.Loans;

namespace Toolshed.Reports;

/// <summary>§11: reports for staff. A member-role caller gets 403 before any validation (AUTH-6).</summary>
public static class ReportsEndpoints
{
    public static IEndpointRouteBuilder MapReports(this IEndpointRouteBuilder app)
    {
        var reports = app.MapGroup("/reports");
        reports.MapGet("/utilization", Utilization);
        reports.MapGet("/overdue", Overdue);
        return app;
    }

    /// <summary>REP-1: per current category over <c>[from, to)</c> (1 to 366 days).</summary>
    private static async Task<IResult> Utilization(HttpContext http, RequestDb db, IClock clock)
    {
        RequestChecks.Authorize(http, Role.Staff);

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var from = query.Date("from");
        var to = query.Date("to");
        if (from.State == FieldState.Absent) errors.Add("from", "is required");
        if (to.State == FieldState.Absent) errors.Add("to", "is required");
        if (from.HasValue && to.HasValue && to.Value.DayNumber - from.Value.DayNumber is < 1 or > 366)
        {
            errors.Add("to", "must be 1 to 366 days after from");
        }
        errors.ThrowIfAny();

        var (connection, transaction) = await db.BeginAsync(http.RequestAborted, IsolationLevel.RepeatableRead);
        var rows = await UtilizationReport.ReadAsync(connection, transaction, from.Value, to.Value, clock.Today);
        return Results.Json(new
        {
            rows = rows.Select(row => new
            {
                category = row.Category,
                toolCount = row.ToolCount,
                loanDays = row.LoanDays,
                utilization = row.Utilization,
                revenueCents = row.RevenueCents,
            }),
        });
    }

    /// <summary>
    /// REP-2: active loans past their due date, most overdue first, then by id, with the late fee a return today would post
    /// (LOAN-4). Not paginated.
    /// </summary>
    private static async Task<IResult> Overdue(HttpContext http, RequestDb db, IClock clock)
    {
        RequestChecks.Authorize(http, Role.Staff);

        var today = clock.Today;
        var loans = await ReportQueries.OverdueLoansAsync(await db.ConnectionAsync(http.RequestAborted), today);
        var items = loans.Select(loan =>
        {
            var daysOverdue = today.DayNumber - loan.DueDate.DayNumber;
            return new
            {
                loan = LoanResource.From(loan),
                daysOverdue,
                accruedLateFeeCents = LoanReturn.LateFeeCents(loan, today),
            };
        });
        return Results.Json(new { items });
    }
}
