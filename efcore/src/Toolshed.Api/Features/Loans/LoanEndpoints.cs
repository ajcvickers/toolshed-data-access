using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

public static class LoanEndpoints
{
    public static void MapLoans(this IEndpointRouteBuilder app)
    {
        app.MapPost("/loans", CreateLoan.Handle).Access(Allowed.Staff).WithIdempotency();
        app.MapGet("/loans", ListLoans.Handle).Access(Allowed.Anyone);
        app.MapGet("/loans/{id}", GetLoan.Handle).Access(Visible.Loan, Allowed.Anyone);
        app.MapPost("/loans/{id}/return", ReturnLoan.Handle).Access(Visible.Loan, Allowed.Staff);
    }
}
