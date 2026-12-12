using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

public class ReservationExpiryTests(ApiFixture fixture) : ReservationTestBase(fixture)
{
    [Fact]
    public async Task RES8_reserved_reservation_expires_after_its_start_date_with_a_no_show_fee()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var id = ApiClient.Id(await Api.ReserveAsync(key, await ToolAsync(new { dailyFeeCents = 300 }), Day(1), Day(3)));

        await MoveClockAsync("2030-03-03T00:00:00Z");

        Assert.Equal("expired", (await Api.GetJsonAsync($"/reservations/{id}", key)).GetProperty("status").GetString());
        Assert.Equal(300, await BalanceAsync(memberId));
        var fee = Assert.Single(await EntriesAsync(memberId));
        Assert.Equal("no-show-fee", Str(fee, "type"));
        Assert.Equal(300, fee.GetProperty("amountCents").GetInt64());
        Assert.Equal(id, Str(fee, "reservationId"));
        Assert.Null(Str(fee, "loanId"));
        Assert.Equal("2030-03-03T00:00:00Z", Str(fee, "postedAt"));
    }

    [Fact]
    public async Task RES8_not_expired_during_its_start_date()
    {
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(1), Day(3)));

        await MoveClockAsync("2030-03-02T23:59:00Z");

        Assert.Equal("reserved", (await Api.GetJsonAsync($"/reservations/{id}")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task RES8_fee_is_posted_once_under_concurrent_reads()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var id = ApiClient.Id(await Api.ReserveAsync(key, await ToolAsync(), Day(1), Day(2)));
        await MoveClockAsync("2030-03-05T08:00:00Z");

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Api.GetAsync($"/reservations/{id}", key)));
        await Fixture.RestartAsync();
        await Api.GetAsync($"/reservations/{id}", key);

        Assert.All(responses, r => Assert.Equal(200, (int)r.StatusCode));
        Assert.Single(await EntriesAsync(memberId), e => Str(e, "reservationId") == id);
        Assert.Equal(300, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task FEE2_zero_fee_reservation_expires_without_entry()
    {
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(new { dailyFeeCents = 0 }), Day(1), Day(2)));

        await MoveClockAsync("2030-03-03T00:00:00Z");

        Assert.Equal("expired", (await Api.GetJsonAsync($"/reservations/{id}")).GetProperty("status").GetString());
        Assert.Empty(await EntriesAsync(ApiClient.Id(await Api.GetJsonAsync("/members/me"))));
    }

    [Fact]
    public async Task RES8_expiry_frees_the_active_limit_and_the_tool()
    {
        var (_, key) = await Api.CreateMemberAsync();
        var toolId = await ToolAsync();
        await Api.ReserveAsync(key, toolId, Day(1), Day(4));
        await Api.ReserveAsync(key, await ToolAsync(), Day(1), Day(2));
        await Api.ReserveAsync(key, await ToolAsync(), Day(1), Day(2));

        await MoveClockAsync("2030-03-03T09:00:00Z");

        await Api.ReserveAsync(key, toolId, Day(2), Day(4));
    }

    [Fact]
    public async Task FEE1_no_show_fee_uses_the_fee_at_reservation_time()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var toolId = await ToolAsync(new { dailyFeeCents = 300 });
        await Api.ReserveAsync(key, toolId, Day(1), Day(2));
        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { dailyFeeCents = 999 },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        await MoveClockAsync("2030-03-04T00:00:00Z");

        Assert.Equal(300, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task RES7_expired_reservation_cannot_be_cancelled()
    {
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(1), Day(2)));
        await MoveClockAsync("2030-03-03T00:00:00Z");

        await Problem.AssertAsync(await Api.PostAsync($"/reservations/{id}/cancel", ApiClient.AdminKey), 409, "invalid-state");
    }
}
