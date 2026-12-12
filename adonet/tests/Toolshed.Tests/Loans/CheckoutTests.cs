using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

public class CheckoutTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    [Fact]
    public async Task LOAN1_reservation_checkout_creates_loan_fee_and_updates_reservation()
    {
        var toolId = await ToolAsync(new { assetTag = "PWR-0042", name = "Drill", dailyFeeCents = 300, depositCents = 5000 });
        var (memberId, memberKey) = await Api.CreateMemberAsync(displayName: "Pat");
        var reservationId = ApiClient.Id(await Api.ReserveAsync(memberKey, toolId, Day(0), Day(3)));

        var response = await CheckoutAsync(reservationId);

        Assert.Equal(201, (int)response.StatusCode);
        var loan = await ApiClient.JsonAsync(response);
        var loanId = ApiClient.Id(loan);
        Assert.Equal($"/loans/{loanId}", response.Headers.Location!.OriginalString);
        Assert.Equal(toolId, loan.GetProperty("tool").GetProperty("id").GetString());
        Assert.Equal("PWR-0042", loan.GetProperty("tool").GetProperty("assetTag").GetString());
        Assert.Equal("Drill", loan.GetProperty("tool").GetProperty("name").GetString());
        Assert.Equal(memberId, loan.GetProperty("member").GetProperty("id").GetString());
        Assert.Equal("Pat", loan.GetProperty("member").GetProperty("displayName").GetString());
        Assert.Equal(reservationId, Str(loan, "reservationId"));
        Assert.Equal(Day(0), Str(loan, "checkoutDate"));
        Assert.Equal(Day(3), Str(loan, "dueDate"));
        Assert.Null(Str(loan, "returnedDate"));
        Assert.Null(Str(loan, "returnCondition"));
        Assert.Equal(300, loan.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal(5000, loan.GetProperty("depositCents").GetInt64());
        Assert.Equal("held", Str(loan, "depositStatus"));
        Assert.Equal("active", Str(loan, "status"));

        var reservation = await Api.GetJsonAsync($"/reservations/{reservationId}");
        Assert.Equal("checked-out", Str(reservation, "status"));
        Assert.Equal(loanId, Str(reservation, "loanId"));
        Assert.Equal(900, await BalanceAsync(memberId));
        var rental = Assert.Single(await EntriesAsync(memberId));
        Assert.Equal("rental-fee", Str(rental, "type"));
        Assert.Equal(900, rental.GetProperty("amountCents").GetInt64());
        Assert.Equal(loanId, Str(rental, "loanId"));
        Assert.Equal(reservationId, Str(rental, "reservationId"));
    }

    [Fact]
    public async Task FEE1_checkout_uses_the_fee_from_reservation_time()
    {
        var toolId = await ToolAsync(new { dailyFeeCents = 300 });
        var (memberId, key) = await Api.CreateMemberAsync();
        var reservationId = ApiClient.Id(await Api.ReserveAsync(key, toolId, Day(0), Day(2)));
        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { dailyFeeCents = 999 },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        var loan = await ApiClient.JsonAsync(await CheckoutAsync(reservationId));

        Assert.Equal(300, loan.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal(600, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task LOAN1_reservation_not_starting_today_is_invalid_state()
    {
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(1), Day(2)));

        await Problem.AssertAsync(await CheckoutAsync(reservationId), 409, "invalid-state");
    }

    [Fact]
    public async Task LOAN1_cancelled_reservation_is_invalid_state()
    {
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(0), Day(2)));
        await Api.PostAsync($"/reservations/{reservationId}/cancel", ApiClient.AdminKey);

        await Problem.AssertAsync(await CheckoutAsync(reservationId), 409, "invalid-state");
    }

    [Fact]
    public async Task LOAN1_broken_tool_is_unavailable()
    {
        var toolId = await ToolAsync();
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(0), Day(2)));
        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { condition = "broken" },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        await Problem.AssertAsync(await CheckoutAsync(reservationId), 409, "tool-unavailable");
    }

    [Fact]
    public async Task LOAN1_tool_still_out_on_an_overdue_loan_is_unavailable()
    {
        var (_, toolId, _) = await NewLoanAsync(days: 1);
        var (memberId, _) = await Api.CreateMemberAsync();
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(2), Day(3), memberId));
        await MoveClockAsync("2030-03-03T09:00:00Z");

        await Problem.AssertAsync(await CheckoutAsync(reservationId), 409, "tool-unavailable");
    }

    [Fact]
    public async Task LOAN1_suspension_and_limits_are_not_rechecked()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var reservationId = ApiClient.Id(await Api.ReserveAsync(key, await ToolAsync(), Day(0), Day(2)));
        await Api.SuspendAsync(memberId);

        Assert.Equal(201, (int)(await CheckoutAsync(reservationId)).StatusCode);
    }

    [Theory]
    [InlineData("\"nope\"")]
    [InlineData("5")]
    [InlineData("true")]
    public async Task LOAN1_bad_reservationId_is_validation(string value) =>
        await Problem.AssertValidationAsync(
            await Api.PostAsync("/loans", ApiClient.AdminKey, rawBody: $$"""{"reservationId": {{value}}, "toolId": "x"}"""),
            "reservationId");

    [Fact]
    public async Task LOAN1_member_is_403_and_suspended_staff_is_member_suspended()
    {
        var (_, memberKey) = await Api.CreateMemberAsync();
        var (staffId, staffKey) = await Api.CreateMemberAsync("staff");
        await Api.SuspendAsync(staffId);

        await Problem.AssertAsync(await Api.PostAsync("/loans", memberKey, rawBody: "{}"), 403, "forbidden");
        await Problem.AssertAsync(await Api.PostAsync("/loans", staffKey, rawBody: "{}"), 403, "member-suspended");
    }

    [Fact]
    public async Task LOAN1_concurrent_checkouts_of_one_reservation_one_wins()
    {
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(0), Day(2)));

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => CheckoutAsync(reservationId)));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 201))
            await Problem.AssertAsync(r, 409, "invalid-state");
        Assert.Single(await AllAsync("/loans"));
        Assert.Single(await EntriesAsync(ApiClient.Id(await Api.GetJsonAsync("/members/me")), "rental-fee"));
    }

    [Fact]
    public async Task RES7_concurrent_cancel_and_checkout_exactly_one_succeeds()
    {
        for (var round = 0; round < 5; round++)
        {
            var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(0), Day(1),
                (await Api.CreateMemberAsync()).Id));

            var responses = await Task.WhenAll(CheckoutAsync(reservationId), Api.PostAsync($"/reservations/{reservationId}/cancel", ApiClient.AdminKey));

            Assert.Single(responses, r => (int)r.StatusCode is 200 or 201);
            await Problem.AssertAsync(responses.Single(r => (int)r.StatusCode is not (200 or 201)), 409, "invalid-state");
        }
    }

    [Fact]
    public async Task FEE2_zero_fee_checkout_posts_no_rental_entry()
    {
        var (_, _, memberId) = await NewLoanAsync(fee: 0);

        Assert.Empty(await EntriesAsync(memberId));
    }
}
