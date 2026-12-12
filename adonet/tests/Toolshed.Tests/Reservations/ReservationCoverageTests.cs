using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Reservations;

public class ReservationCoverageTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    [Fact]
    public async Task RES8_expiry_is_reflected_by_every_read_and_rule()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var toolId = await ToolAsync(new { dailyFeeCents = 300 });
        var id = ApiClient.Id(await Api.ReserveAsync(key, toolId, Day(1), Day(4)));

        await MoveClockAsync("2030-03-03T08:00:00Z");

        var expired = (await Api.GetJsonAsync("/reservations?status=expired")).GetProperty("items").EnumerateArray().Select(ApiClient.Id);
        Assert.Equal([id], expired);
        Assert.Empty((await Api.GetJsonAsync($"/tools/{toolId}/availability?from={Day(0)}&to={Day(10)}")).GetProperty("busy").EnumerateArray());
        var entry = (await Api.GetJsonAsync($"/members/{memberId}/statement?from=2030-03-01&to=2030-03-31")).GetProperty("entries")[0];
        Assert.Equal(("no-show-fee", "2030-03-03T00:00:00Z", id), (Str(entry, "type"), Str(entry, "postedAt"), Str(entry, "reservationId")));
        await Problem.AssertAsync(await CheckoutAsync(id), 409, "invalid-state");
        Assert.Equal(204, (int)(await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey,
            ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")))).StatusCode);
    }

    [Fact]
    public async Task RES8_first_read_after_a_restart_expires_and_posts_the_fee()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var id = ApiClient.Id(await Api.ReserveAsync(key, await ToolAsync(new { dailyFeeCents = 300 }), Day(1), Day(2)));
        await MoveClockAsync("2030-03-05T08:00:00Z");

        await Fixture.RestartAsync();

        Assert.Equal("expired", Str(await Api.GetJsonAsync($"/reservations/{id}", key), "status"));
        Assert.Equal(300, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task RES8_set_clock_advancing_past_midnight_expires_without_another_clock_change()
    {
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(0), Day(1)));
        await MoveClockAsync("2030-03-01T23:59:58Z");
        Assert.Equal("reserved", Str(await Api.GetJsonAsync($"/reservations/{id}"), "status"));

        await Task.Delay(TimeSpan.FromSeconds(3));

        Assert.Equal("expired", Str(await Api.GetJsonAsync($"/reservations/{id}"), "status"));
    }

    [Fact]
    public async Task RES8_later_clock_moves_post_no_second_fee()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        await Api.ReserveAsync(key, await ToolAsync(new { dailyFeeCents = 300 }), Day(1), Day(2));

        await MoveClockAsync("2030-03-04T08:00:00Z");
        await Api.GetAsync("/members/me", key);
        await MoveClockAsync("2030-03-20T08:00:00Z");
        await Api.GetAsync("/members/me", key);

        Assert.Equal(300, await BalanceAsync(memberId));
        Assert.Single(await EntriesAsync(memberId, "no-show-fee"));
    }

    [Fact]
    public async Task RES1_suspended_member_naming_another_member_gets_forbidden_first()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var (otherId, _) = await Api.CreateMemberAsync();
        await Api.SuspendAsync(memberId);

        await Problem.AssertAsync(await Api.PostAsync("/reservations", key,
            new { toolId = await ToolAsync(), memberId = otherId, startDate = Day(1), endDate = Day(2) }), 403, "forbidden");
    }

    [Theory]
    [InlineData("5")]
    [InlineData("\"\"")]
    [InlineData("[]")]
    public async Task RES2_staff_memberId_of_wrong_type_or_unknown_is_keyed_memberId(string memberId)
    {
        var toolId = await ToolAsync();

        await Problem.AssertValidationAsync(await Api.PostAsync("/reservations", ApiClient.AdminKey,
            rawBody: $$"""{"toolId": "{{toolId}}", "memberId": {{memberId}}, "startDate": "{{Day(1)}}", "endDate": "{{Day(2)}}"}"""),
            "memberId");
    }

    [Fact]
    public async Task RES3_rule2_comes_before_rule3_and_rule4_before_rule5()
    {
        var (suspendedId, _) = await Api.CreateMemberAsync();
        await NewLoanAsync(days: 1, fee: 6000, memberId: suspendedId);
        await Api.SuspendAsync(suspendedId);
        await Problem.AssertAsync(await Api.PostAsync("/reservations", ApiClient.AdminKey,
            new { toolId = await ToolAsync(), memberId = suspendedId, startDate = Day(1), endDate = Day(2) }), 403, "member-suspended");

        var (_, key) = await Api.CreateMemberAsync();
        var busyTool = await ToolAsync();
        await Api.ReserveAsync(ApiClient.AdminKey, busyTool, Day(1), Day(2));
        for (var i = 0; i < 3; i++) await Api.ReserveAsync(key, await ToolAsync(), Day(1), Day(2));
        await Problem.AssertAsync(await Api.PostAsync("/reservations", key,
            new { toolId = busyTool, startDate = Day(1), endDate = Day(2) }), 409, "active-limit-exceeded");
    }

    [Fact]
    public async Task RES7_checked_out_reservation_cannot_be_cancelled()
    {
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(0), Day(1), (await Api.CreateMemberAsync()).Id));
        await ApiClient.ExpectAsync(await CheckoutAsync(id), 201);

        await Problem.AssertAsync(await Api.PostAsync($"/reservations/{id}/cancel", ApiClient.AdminKey), 409, "invalid-state");
        Assert.Equal("checked-out", Str(await Api.GetJsonAsync($"/reservations/{id}"), "status"));
    }

    [Fact]
    public async Task RES6_a_reservation_may_start_on_an_active_loans_due_date()
    {
        var (_, toolId, _) = await NewLoanAsync(days: 3);
        var (memberId, _) = await Api.CreateMemberAsync();

        Assert.Equal(201, (int)(await Api.PostAsync("/reservations", ApiClient.AdminKey,
            new { toolId, memberId, startDate = Day(3), endDate = Day(4) })).StatusCode);
        await Problem.AssertAsync(await Api.PostAsync("/reservations", ApiClient.AdminKey,
            new { toolId, memberId, startDate = Day(2), endDate = Day(3) }), 409, "reservation-conflict");
    }

    [Fact]
    public async Task FEE1_late_fee_on_a_reserved_loan_uses_the_fee_from_reservation_time()
    {
        var toolId = await ToolAsync(new { dailyFeeCents = 100 });
        var (memberId, _) = await Api.CreateMemberAsync();
        var reservationId = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(0), Day(1), memberId));
        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { dailyFeeCents = 999 },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));
        var loanId = ApiClient.Id(await ApiClient.JsonAsync(await CheckoutAsync(reservationId)));
        await MoveClockAsync("2030-03-04T09:00:00Z");

        await ReturnAsync(loanId);

        Assert.Equal(100 + 2 * 100 * 2, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task PAGE3_reservation_cursor_rules()
    {
        for (var i = 0; i < 3; i++)
            await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(1), Day(2), (await Api.CreateMemberAsync()).Id);
        var cursor = (await Api.GetJsonAsync("/reservations?limit=1&status=reserved&status=cancelled")).GetProperty("nextCursor").GetString()!;

        Assert.Equal(200, (int)(await Api.GetAsync($"/reservations?limit=1&status=cancelled&status=reserved&status=reserved&cursor={cursor}", ApiClient.AdminKey)).StatusCode);
        await Problem.AssertAsync(await Api.GetAsync($"/reservations?limit=1&status=reserved&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
        await Problem.AssertAsync(await Api.GetAsync($"/loans?limit=1&status=reserved&status=cancelled&cursor={cursor}", ApiClient.AdminKey), 400, "validation");
        await Problem.AssertAsync(await Api.GetAsync($"/loans?limit=1&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
        var tampered = cursor[..10] + (cursor[10] == 'a' ? 'b' : 'a') + cursor[11..];
        await Problem.AssertAsync(await Api.GetAsync($"/reservations?limit=1&status=reserved&status=cancelled&cursor={tampered}", ApiClient.AdminKey), 400, "invalid-cursor");
    }
}
