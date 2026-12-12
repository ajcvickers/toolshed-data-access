using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class RotateApiKeyTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private static async Task<string> NewKeyFromAsync(HttpResponseMessage response)
    {
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var key = (await response.ReadJsonAsync()).GetProperty("apiKey").GetString()!;
        Assert.Matches("^[A-Za-z0-9._~-]{16,128}$", key);
        return key;
    }

    [Fact]
    public async Task A_member_rotates_their_own_key()
    {
        var member = await app.CreateMemberAsync();

        var newKey = await NewKeyFromAsync(await app.As(member).PostAsync($"/members/{member.Id}/api-key", null));

        await (await app.As(member).GetAsync("/members/me")).ShouldBeProblemAsync(401, "unauthenticated");
        var me = await app.WithKey(newKey).GetAsync("/members/me");
        Assert.Equal(200, (int)me.StatusCode);
        Assert.Equal(member.ETag, me.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task Admin_rotates_another_members_key()
    {
        var member = await app.CreateMemberAsync();

        var newKey = await NewKeyFromAsync(await app.Admin().PostAsync($"/members/{member.Id}/api-key", null));

        Assert.NotEqual(member.ApiKey, newKey);
        Assert.Equal(200, (int)(await app.WithKey(newKey).GetAsync("/members/me")).StatusCode);
    }

    [Fact]
    public async Task Staff_naming_another_member_is_forbidden()
    {
        var staff = await app.CreateMemberAsync("staff");
        var other = await app.CreateMemberAsync();

        var response = await app.As(staff).PostAsync($"/members/{other.Id}/api-key", null);

        await response.ShouldBeProblemAsync(403, "forbidden");
        Assert.Equal(200, (int)(await app.As(other).GetAsync("/members/me")).StatusCode);
    }

    [Fact]
    public async Task A_member_naming_another_member_gets_404()
    {
        var member = await app.CreateMemberAsync();
        var other = await app.CreateMemberAsync();

        var response = await app.As(member).PostAsync($"/members/{other.Id}/api-key", null);

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task Unknown_member_gets_404()
    {
        var response = await app.Admin().PostAsync("/members/unknown~id/api-key", null);

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task A_suspended_member_cannot_rotate()
    {
        var member = await app.CreateMemberAsync();
        await app.SetStatusAsync(member.Id, "suspended");

        var response = await app.As(member).PostAsync($"/members/{member.Id}/api-key", null);

        await response.ShouldBeProblemAsync(403, "member-suspended");
    }

    [Theory]
    [InlineData("not json", "text/plain")]
    [InlineData("[1,2]", "application/json")]
    [InlineData("""{"apiKey":"chosen-by-client-123"}""", "application/json")]
    public async Task Any_body_is_ignored(string body, string mediaType)
    {
        var member = await app.CreateMemberAsync();

        var response = await app.As(member).PostAsync(
            $"/members/{member.Id}/api-key", new StringContent(body, System.Text.Encoding.UTF8, mediaType));

        Assert.NotEqual("chosen-by-client-123", await NewKeyFromAsync(response));
    }

    [Fact]
    public async Task The_built_in_admin_rotates_its_key_and_a_reset_restores_the_configured_one()
    {
        var newKey = await NewKeyFromAsync(await app.Admin().PostAsync($"/members/{await AdminIdAsync()}/api-key", null));
        await (await app.Admin().GetAsync("/members/me")).ShouldBeProblemAsync(401, "unauthenticated");
        Assert.Equal(200, (int)(await app.WithKey(newKey).GetAsync("/members/me")).StatusCode);

        await app.ResetAsync();

        Assert.Equal(200, (int)(await app.Admin().GetAsync("/members/me")).StatusCode);
        await (await app.WithKey(newKey).GetAsync("/members/me")).ShouldBeProblemAsync(401, "unauthenticated");
    }

    private async Task<string> AdminIdAsync() =>
        (await (await app.Admin().GetAsync("/members/me")).ReadJsonAsync()).GetProperty("id").GetString()!;
}
