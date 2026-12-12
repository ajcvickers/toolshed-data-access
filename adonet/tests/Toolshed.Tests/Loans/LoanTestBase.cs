using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Reservations;

namespace Toolshed.Tests.Loans;

public abstract class LoanTestBase(ApiFixture fixture) : ReservationTestBase(fixture)
{
    protected Task<HttpResponseMessage> CheckoutAsync(string reservationId, string key = ApiClient.AdminKey) =>
        Api.PostAsync("/loans", key, new { reservationId });

    protected Task<HttpResponseMessage> WalkInAsync(string toolId, string memberId, string dueDate, string key = ApiClient.AdminKey) =>
        Api.PostAsync("/loans", key, new { toolId, memberId, dueDate });

    protected Task<HttpResponseMessage> ReturnAsync(string loanId, string condition = "good", string key = ApiClient.AdminKey) =>
        Api.PostAsync($"/loans/{loanId}/return", key, new { condition });

    /// <summary>A walk-in loan of a new tool, due in <paramref name="days"/> days; returns (loanId, toolId, memberId).</summary>
    protected async Task<(string LoanId, string ToolId, string MemberId)> NewLoanAsync(int days = 3, long fee = 300, string? memberId = null)
    {
        var toolId = await ToolAsync(new { dailyFeeCents = fee });
        memberId ??= (await Api.CreateMemberAsync()).Id;
        var loan = await ApiClient.JsonAsync(await ApiClient.ExpectAsync(await WalkInAsync(toolId, memberId, Day(days)), 201));
        return (ApiClient.Id(loan), toolId, memberId);
    }

    protected Task<object?> CountAsync(string sql, params (string, object)[] args) => Fixture.ScalarAsync(sql, args);
}
