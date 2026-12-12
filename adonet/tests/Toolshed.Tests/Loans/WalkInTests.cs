using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

public class WalkInTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    [Fact]
    public async Task LOAN1_walk_in_uses_current_fee_and_has_no_reservation()
    {
        var toolId = await ToolAsync(new { dailyFeeCents = 250 });
        var (memberId, _) = await Api.CreateMemberAsync();

        var response = await WalkInAsync(toolId, memberId, Day(4));

        var loan = await ApiClient.JsonAsync(await ApiClient.ExpectAsync(response, 201));
        Assert.Null(Str(loan, "reservationId"));
        Assert.Equal(Day(0), Str(loan, "checkoutDate"));
        Assert.Equal(Day(4), Str(loan, "dueDate"));
        Assert.Equal(250, loan.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal(1000, await BalanceAsync(memberId));
        var rental = Assert.Single(await EntriesAsync(memberId, "rental-fee"));
        Assert.Equal(ApiClient.Id(loan), Str(rental, "loanId"));
        Assert.Null(Str(rental, "reservationId"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(-1)]
    public async Task LOAN1_due_date_must_be_1_to_14_days_ahead(int days)
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        await Problem.AssertValidationAsync(await WalkInAsync(await ToolAsync(), memberId, Day(days)), "dueDate");
    }

    [Fact]
    public async Task LOAN1_walk_in_fields_are_required_and_must_exist()
    {
        await Problem.AssertValidationAsync(await Api.PostAsync("/loans", ApiClient.AdminKey, rawBody: """{"reservationId": null}"""),
            "toolId", "memberId", "dueDate");
        await Problem.AssertValidationAsync(await WalkInAsync("nope", "nobody", Day(2)), "toolId", "memberId");
    }

    [Fact]
    public async Task LOAN1_tool_with_active_loan_is_unavailable()
    {
        var (_, toolId, _) = await NewLoanAsync();
        var (memberId, _) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await WalkInAsync(toolId, memberId, Day(2)), 409, "tool-unavailable");
    }

    [Fact]
    public async Task LOAN1_walk_in_follows_RES3_rules()
    {
        var (suspendedId, _) = await Api.CreateMemberAsync();
        await Api.SuspendAsync(suspendedId);
        await Problem.AssertAsync(await WalkInAsync(await ToolAsync(), suspendedId, Day(2)), 403, "member-suspended");

        var (busyId, _) = await Api.CreateMemberAsync();
        for (var i = 0; i < 3; i++) await NewLoanAsync(memberId: busyId, fee: 0);
        await Problem.AssertAsync(await WalkInAsync(await ToolAsync(), busyId, Day(2)), 409, "active-limit-exceeded");

        var reservedTool = await ToolAsync();
        await Api.ReserveAsync(ApiClient.AdminKey, reservedTool, Day(2), Day(4));
        var (memberId, _) = await Api.CreateMemberAsync();
        await Problem.AssertAsync(await WalkInAsync(reservedTool, memberId, Day(3)), 409, "reservation-conflict");
        Assert.Equal(201, (int)(await WalkInAsync(reservedTool, memberId, Day(2))).StatusCode);
    }

    [Fact]
    public async Task LOAN1_the_members_own_reservation_blocks_a_walk_in_of_that_tool()
    {
        // v0.9 C-8: a reservation is checked out with the reservation form, not as a walk-in.
        var (memberId, key) = await Api.CreateMemberAsync();
        var toolId = await ToolAsync();
        var reservationId = ApiClient.Id(await Api.ReserveAsync(key, toolId, Day(0), Day(2)));

        await Problem.AssertAsync(await WalkInAsync(toolId, memberId, Day(1)), 409, "reservation-conflict");
        Assert.Equal(201, (int)(await CheckoutAsync(reservationId)).StatusCode);
    }

    [Fact]
    public async Task LOAN1_walk_in_balance_limit()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await NewLoanAsync(days: 2, fee: 2501, memberId: memberId);

        await Problem.AssertAsync(await WalkInAsync(await ToolAsync(), memberId, Day(2)), 409, "balance-limit-exceeded");
    }

    [Fact]
    public async Task RES4_walk_in_burst_for_one_tool_one_wins()
    {
        var toolId = await ToolAsync();
        var members = new List<string>();
        for (var i = 0; i < 10; i++) members.Add((await Api.CreateMemberAsync()).Id);

        var responses = await Task.WhenAll(members.Select(m => WalkInAsync(toolId, m, Day(2))));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 201))
            await Problem.AssertAsync(r, 409, "tool-unavailable");
    }

    [Fact]
    public async Task RES4_mixed_burst_of_reservations_and_walk_ins_for_one_member_respects_limit()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var tools = new List<string>();
        for (var i = 0; i < 8; i++) tools.Add(await ToolAsync(new { dailyFeeCents = 0 }));

        var responses = await Task.WhenAll(tools.Select((t, i) => i % 2 == 0
            ? WalkInAsync(t, memberId, Day(2))
            : Api.PostAsync("/reservations", key, new { toolId = t, startDate = Day(1), endDate = Day(2) })));

        Assert.Equal(3, responses.Count(r => (int)r.StatusCode == 201));
        foreach (var r in responses.Where(r => (int)r.StatusCode != 201))
            await Problem.AssertAsync(r, 409, "active-limit-exceeded");
    }
}
