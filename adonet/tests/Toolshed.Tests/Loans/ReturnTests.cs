using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

public class ReturnTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    [Fact]
    public async Task LOAN4_on_time_return_releases_deposit_and_updates_tool_condition()
    {
        var (loanId, toolId, memberId) = await NewLoanAsync(days: 3);
        var toolETag = await Api.ETagOfAsync($"/tools/{toolId}");
        await MoveClockAsync("2030-03-04T12:00:00Z");

        var response = await ReturnAsync(loanId, "worn");

        var loan = await ApiClient.JsonAsync(await ApiClient.ExpectAsync(response, 200));
        Assert.Equal("returned", Str(loan, "status"));
        Assert.Equal(Day(3), Str(loan, "returnedDate"));
        Assert.Equal("worn", Str(loan, "returnCondition"));
        Assert.Equal("released", Str(loan, "depositStatus"));
        Assert.Equal("worn", Str(await Api.GetJsonAsync($"/tools/{toolId}"), "condition"));
        Assert.NotEqual(toolETag, await Api.ETagOfAsync($"/tools/{toolId}"));
        Assert.Equal(900, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task ETAG1_return_in_same_condition_keeps_tool_etag()
    {
        var (loanId, toolId, _) = await NewLoanAsync();
        var toolETag = await Api.ETagOfAsync($"/tools/{toolId}");

        await ApiClient.ExpectAsync(await ReturnAsync(loanId, "good"), 200);

        Assert.Equal(toolETag, await Api.ETagOfAsync($"/tools/{toolId}"));
    }

    [Fact]
    public async Task LOAN4_late_return_posts_late_fee_of_twice_the_daily_fee_per_day()
    {
        var (loanId, _, memberId) = await NewLoanAsync(days: 3, fee: 300);
        await MoveClockAsync("2030-03-06T08:00:00Z");

        await ApiClient.ExpectAsync(await ReturnAsync(loanId), 200);

        Assert.Equal(900 + 1200, await BalanceAsync(memberId));
        var late = Assert.Single(await EntriesAsync(memberId, "late-fee"));
        Assert.Equal(1200, late.GetProperty("amountCents").GetInt64());
        Assert.Equal(loanId, Str(late, "loanId"));
        Assert.Null(Str(late, "reservationId"));
    }

    [Fact]
    public async Task LED2_late_fee_carries_the_loans_reservation_id()
    {
        var toolId = await ToolAsync();
        var (memberId, _) = await Api.CreateMemberAsync();
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(0), Day(1), memberId));
        var loanId = ApiClient.Id(await ApiClient.JsonAsync(await CheckoutAsync(reservationId)));
        await MoveClockAsync("2030-03-03T08:00:00Z");

        await ReturnAsync(loanId);

        Assert.Equal(reservationId, Str(Assert.Single(await EntriesAsync(memberId, "late-fee")), "reservationId"));
        Assert.Equal("checked-out", Str(await Api.GetJsonAsync($"/reservations/{reservationId}"), "status"));
    }

    [Fact]
    public async Task LOAN4_broken_return_forfeits_deposit()
    {
        var (loanId, toolId, _) = await NewLoanAsync();

        var loan = await ApiClient.JsonAsync(await ReturnAsync(loanId, "broken"));

        Assert.Equal("forfeited", Str(loan, "depositStatus"));
        Assert.Equal("broken", Str(await Api.GetJsonAsync($"/tools/{toolId}"), "condition"));
    }

    [Fact]
    public async Task LOAN4_returning_twice_is_invalid_state()
    {
        var (loanId, _, _) = await NewLoanAsync();
        await ReturnAsync(loanId);

        await Problem.AssertAsync(await ReturnAsync(loanId), 409, "invalid-state");
    }

    [Fact]
    public async Task LOAN4_concurrent_returns_one_wins_and_late_fee_posted_once()
    {
        var (loanId, _, memberId) = await NewLoanAsync(days: 1);
        await MoveClockAsync("2030-03-05T08:00:00Z");

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => ReturnAsync(loanId)));

        Assert.Single(responses, r => (int)r.StatusCode == 200);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 200))
            await Problem.AssertAsync(r, 409, "invalid-state");
        Assert.Single(await EntriesAsync(memberId, "late-fee"));
    }

    [Fact]
    public async Task AUTH5_member_returning_own_loan_is_403_others_404()
    {
        var (memberId, memberKey) = await Api.CreateMemberAsync();
        var (loanId, _, _) = await NewLoanAsync(memberId: memberId);
        var (otherLoanId, _, _) = await NewLoanAsync();

        await Problem.AssertAsync(await ReturnAsync(loanId, key: memberKey), 403, "forbidden");
        await Problem.AssertAsync(await ReturnAsync(otherLoanId, key: memberKey), 404, "not-found");
        await Problem.AssertAsync(await ReturnAsync("missing"), 404, "not-found");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"condition": "Good"}""")]
    [InlineData("""{"condition": null}""")]
    public async Task LOAN4_condition_is_required_and_valid(string body)
    {
        var (loanId, _, _) = await NewLoanAsync();

        await Problem.AssertValidationAsync(await Api.PostAsync($"/loans/{loanId}/return", ApiClient.AdminKey, rawBody: body), "condition");
    }

    [Fact]
    public async Task RES6_overdue_loan_keeps_blocking_until_returned()
    {
        var (loanId, toolId, _) = await NewLoanAsync(days: 1);
        await MoveClockAsync("2030-03-04T08:00:00Z");
        var (memberId, _) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.PostAsync("/reservations", ApiClient.AdminKey,
            new { toolId, memberId, startDate = Day(3), endDate = Day(5) }), 409, "reservation-conflict");
        Assert.Equal(201, (int)(await Api.PostAsync("/reservations", ApiClient.AdminKey,
            new { toolId, memberId, startDate = Day(4), endDate = Day(5) })).StatusCode);

        await ReturnAsync(loanId);
        Assert.Equal(201, (int)(await Api.PostAsync("/reservations", ApiClient.AdminKey,
            new { toolId, memberId, startDate = Day(3), endDate = Day(4) })).StatusCode);
    }

    [Fact]
    public async Task TOOL8_active_loans_show_as_busy_and_overdue_ones_until_tomorrow()
    {
        var (_, toolId, _) = await NewLoanAsync(days: 2);
        Assert.Equal(Day(2), Str((await Api.GetJsonAsync($"/tools/{toolId}/availability?from={Day(0)}&to={Day(10)}"))
            .GetProperty("busy")[0], "to"));

        await MoveClockAsync("2030-03-06T08:00:00Z");

        var busy = (await Api.GetJsonAsync($"/tools/{toolId}/availability?from={Day(0)}&to={Day(10)}")).GetProperty("busy")[0];
        Assert.Equal((Day(0), Day(6), "loan"), (Str(busy, "from"), Str(busy, "to"), Str(busy, "kind")));
    }

    [Fact]
    public async Task TOOL5_tool_on_active_loan_is_in_use()
    {
        var (loanId, toolId, _) = await NewLoanAsync();

        await Problem.AssertAsync(await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey,
            ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}"))), 409, "tool-in-use");
        await ReturnAsync(loanId);
        Assert.Equal(204, (int)(await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey,
            ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")))).StatusCode);
    }
}
