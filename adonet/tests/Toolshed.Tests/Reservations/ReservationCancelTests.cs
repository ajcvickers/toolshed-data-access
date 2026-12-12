using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

public class ReservationCancelTests(ApiFixture fixture) : ReservationTestBase(fixture)
{
    private Task<HttpResponseMessage> CancelAsync(string id, string key) => Api.PostAsync($"/reservations/{id}/cancel", key);

    [Fact]
    public async Task RES7_owner_cancels_before_start()
    {
        var (_, key) = await Api.CreateMemberAsync();
        var id = ApiClient.Id(await Api.ReserveAsync(key, await ToolAsync(), Day(1), Day(2)));

        var response = await CancelAsync(id, key);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("cancelled", (await ApiClient.JsonAsync(response)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task RES7_owner_cannot_cancel_on_start_date_but_staff_can()
    {
        var (_, key) = await Api.CreateMemberAsync();
        var (_, staffKey) = await Api.CreateMemberAsync("staff");
        var id = ApiClient.Id(await Api.ReserveAsync(key, await ToolAsync(), Day(0), Day(2)));

        await Problem.AssertAsync(await CancelAsync(id, key), 409, "invalid-state");
        Assert.Equal(200, (int)(await CancelAsync(id, staffKey)).StatusCode);
    }

    [Theory]
    [InlineData("staff")]
    [InlineData("admin")]
    public async Task RES7_staff_can_cancel_their_own_reservation_on_its_start_date(string role)
    {
        // v0.9 C-7: the owner rule (only before the start date) doesn't take away the staff rule (any date).
        var (_, key) = await Api.CreateMemberAsync(role);
        var id = ApiClient.Id(await Api.ReserveAsync(key, await ToolAsync(), Day(0), Day(2)));

        var response = await CancelAsync(id, key);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("cancelled", (await ApiClient.JsonAsync(response)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task RES7_cancelling_twice_is_409()
    {
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(1), Day(2)));
        await ApiClient.ExpectAsync(await CancelAsync(id, ApiClient.AdminKey), 200);

        await Problem.AssertAsync(await CancelAsync(id, ApiClient.AdminKey), 409, "invalid-state");
    }

    [Fact]
    public async Task RES7_other_member_gets_404_and_suspended_owner_gets_403()
    {
        var (ownerId, ownerKey) = await Api.CreateMemberAsync();
        var (_, otherKey) = await Api.CreateMemberAsync();
        var id = ApiClient.Id(await Api.ReserveAsync(ownerKey, await ToolAsync(), Day(1), Day(2)));

        await Problem.AssertAsync(await CancelAsync(id, otherKey), 404, "not-found");
        await Api.SuspendAsync(ownerId);
        await Problem.AssertAsync(await CancelAsync(id, ownerKey), 403, "member-suspended");
    }

    [Fact]
    public async Task RES7_concurrent_cancels_one_wins()
    {
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(1), Day(2)));

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => CancelAsync(id, ApiClient.AdminKey)));

        Assert.Single(responses, r => (int)r.StatusCode == 200);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 200))
            await Problem.AssertAsync(r, 409, "invalid-state");
    }

    [Fact]
    public async Task GEN1_cancel_ignores_body_and_content_type()
    {
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(1), Day(2)));

        var response = await Api.SendAsync(HttpMethod.Post, $"/reservations/{id}/cancel", ApiClient.AdminKey,
            rawBody: "<xml/>", contentType: "application/xml");

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task RES7_cancelled_reservation_frees_the_tool()
    {
        var toolId = await ToolAsync();
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(1), Day(3)));
        await CancelAsync(id, ApiClient.AdminKey);

        await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(1), Day(3));
    }
}
