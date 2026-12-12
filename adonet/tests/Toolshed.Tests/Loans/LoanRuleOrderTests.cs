using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

public class LoanRuleOrderTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    [Fact]
    public async Task LOAN1_reservation_form_ignores_invalid_walk_in_fields()
    {
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(0), Day(1)));

        var response = await Api.PostAsync("/loans", ApiClient.AdminKey,
            rawBody: $$"""{"reservationId": "{{reservationId}}", "toolId": 5, "memberId": [], "dueDate": "x"}""");

        Assert.Equal(201, (int)response.StatusCode);
    }

    [Fact]
    public async Task LOAN1_invalid_state_is_checked_before_tool_unavailable()
    {
        var toolId = await ToolAsync();
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(1), Day(2)));
        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { condition = "broken" },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        await Problem.AssertAsync(await CheckoutAsync(reservationId), 409, "invalid-state");
    }

    [Fact]
    public async Task LOAN4_validation_is_checked_before_invalid_state()
    {
        var (loanId, _, _) = await NewLoanAsync();
        await ReturnAsync(loanId);

        await Problem.AssertValidationAsync(await Api.PostAsync($"/loans/{loanId}/return", ApiClient.AdminKey, rawBody: "{}"), "condition");
    }

    [Fact]
    public async Task LOAN2_deposit_is_the_tools_value_at_checkout()
    {
        var toolId = await ToolAsync(new { depositCents = 5000 });
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(0), Day(1)));
        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { depositCents = 7000 },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        var loan = await ApiClient.JsonAsync(await CheckoutAsync(reservationId));

        Assert.Equal(7000, loan.GetProperty("depositCents").GetInt64());
    }

    [Fact]
    public async Task LOAN1_walk_in_balance_exactly_5000_is_allowed_and_suspension_is_checked_before_balance()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await NewLoanAsync(days: 1, fee: 5000, memberId: memberId);
        Assert.Equal(201, (int)(await WalkInAsync(await ToolAsync(), memberId, Day(1))).StatusCode);

        var (overId, _) = await Api.CreateMemberAsync();
        await NewLoanAsync(days: 1, fee: 5001, memberId: overId);
        await Api.SuspendAsync(overId);

        await Problem.AssertAsync(await WalkInAsync(await ToolAsync(), overId, Day(1)), 403, "member-suspended");
    }

    [Fact]
    public async Task LOAN1_walk_in_balance_includes_no_show_fees()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        await Api.ReserveAsync(key, await ToolAsync(new { dailyFeeCents = 5001 }), Day(1), Day(2));
        await MoveClockAsync("2030-03-03T09:00:00Z");

        await Problem.AssertAsync(await WalkInAsync(await ToolAsync(), memberId, Day(3)), 409, "balance-limit-exceeded");
    }

    [Fact]
    public async Task LOAN5_missing_loan_is_404_and_staff_reads_any_loan()
    {
        var (loanId, _, _) = await NewLoanAsync();
        var (_, staffKey) = await Api.CreateMemberAsync("staff");

        Assert.Equal(200, (int)(await Api.GetAsync($"/loans/{loanId}", staffKey)).StatusCode);
        await Problem.AssertAsync(await Api.GetAsync("/loans/nope", staffKey), 404, "not-found");
    }

    [Fact]
    public async Task LOAN6_staff_memberId_filter_and_empty_value()
    {
        var (mine, _, memberId) = await NewLoanAsync();
        await NewLoanAsync();

        var filtered = await Api.GetJsonAsync($"/loans?memberId={memberId}");
        var empty = await Api.GetJsonAsync("/loans?memberId=");

        Assert.Equal([mine], filtered.GetProperty("items").EnumerateArray().Select(ApiClient.Id));
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
    }
}
