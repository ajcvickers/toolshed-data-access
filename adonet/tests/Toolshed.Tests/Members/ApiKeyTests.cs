using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class ApiKeyTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task MEM8_rotating_own_key_replaces_it_and_keeps_etag()
    {
        var (id, oldKey) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync("/members/me", oldKey);

        var response = await Api.PostAsync($"/members/{id}/api-key", oldKey, rawBody: "ignored", headers: null);

        var newKey = (await ApiClient.JsonAsync(await ApiClient.ExpectAsync(response, 200))).GetProperty("apiKey").GetString()!;
        Assert.NotEqual(oldKey, newKey);
        await Problem.AssertAsync(await Api.GetAsync("/members/me", oldKey), 401, "unauthenticated");
        Assert.Equal(etag, await Api.ETagOfAsync("/members/me", newKey));
    }

    [Fact]
    public async Task MEM8_admin_rotates_anyone()
    {
        var (id, oldKey) = await Api.CreateMemberAsync("staff");

        var response = await Api.PostAsync($"/members/{id}/api-key", ApiClient.AdminKey);

        var newKey = (await ApiClient.JsonAsync(await ApiClient.ExpectAsync(response, 200))).GetProperty("apiKey").GetString()!;
        Assert.Equal(200, (int)(await Api.GetAsync("/members/me", newKey)).StatusCode);
        Assert.Equal(401, (int)(await Api.GetAsync("/members/me", oldKey)).StatusCode);
    }

    [Fact]
    public async Task MEM8_staff_naming_another_member_is_403_member_is_404()
    {
        var (_, staffKey) = await Api.CreateMemberAsync("staff");
        var (_, memberKey) = await Api.CreateMemberAsync();
        var (otherId, _) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.PostAsync($"/members/{otherId}/api-key", staffKey), 403, "forbidden");
        await Problem.AssertAsync(await Api.PostAsync($"/members/{otherId}/api-key", memberKey), 404, "not-found");
    }

    [Fact]
    public async Task MEM8_suspended_member_cannot_rotate()
    {
        var (id, key) = await Api.CreateMemberAsync();
        await Api.SuspendAsync(id);

        await Problem.AssertAsync(await Api.PostAsync($"/members/{id}/api-key", key), 403, "member-suspended");
    }

    [Fact]
    public async Task AUTH2_rotated_admin_key_survives_restart_and_env_key_stops_working()
    {
        var adminId = (await Api.GetJsonAsync("/members/me")).GetProperty("id").GetString();
        var response = await Api.PostAsync($"/members/{adminId}/api-key", ApiClient.AdminKey);
        var newKey = (await ApiClient.JsonAsync(response)).GetProperty("apiKey").GetString()!;

        await Fixture.RestartAsync();

        Assert.Equal(401, (int)(await Api.GetAsync("/members/me", ApiClient.AdminKey)).StatusCode);
        Assert.Equal(200, (int)(await Api.GetAsync("/members/me", newKey)).StatusCode);
    }
}
