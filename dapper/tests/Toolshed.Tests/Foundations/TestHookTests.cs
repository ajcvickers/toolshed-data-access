using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Foundations;

public class TestHookTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task Reset_recreates_the_admin_with_created_at_from_the_set_clock()
    {
        await app.SetClockAsync(new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await app.ResetAsync();

        var createdAt = await AdminCreatedAtAsync(app.Admin());

        Assert.StartsWith("2030-01-01T00:00:0", createdAt);
    }

    [Fact]
    public async Task Clearing_the_clock_returns_to_real_time()
    {
        await app.SetClockAsync(new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await app.ClearClockAsync();
        await app.ResetAsync();

        var createdAt = DateTime.Parse(await AdminCreatedAtAsync(app.Admin())).ToUniversalTime();

        Assert.InRange(createdAt, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task Reset_keeps_the_admin_key_and_gives_the_admin_a_new_identity()
    {
        var before = await IdAsync(app.Admin());

        await app.ResetAsync();

        Assert.NotEqual(before, await IdAsync(app.Admin()));
    }

    /// <summary>AUTH-2 (stage-1 v0.10, C-18): after a reset the built-in admin is an active admin again.</summary>
    [Fact]
    public async Task Reset_recreates_the_admin_as_an_active_admin()
    {
        await app.ResetAsync();

        var admin = await (await app.Admin().GetAsync("/members/me")).ReadJsonAsync();

        Assert.Equal("admin", admin.GetProperty("role").GetString());
        Assert.Equal("active", admin.GetProperty("status").GetString());
        Assert.Equal("admin@toolshed.local", admin.GetProperty("email").GetString());
        Assert.Equal("Administrator", admin.GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task Set_clock_survives_a_restart()
    {
        await app.SetClockAsync(new DateTime(2031, 6, 1, 12, 0, 0, DateTimeKind.Utc));

        await using var restarted = app.WithWebHostBuilder(_ => { });
        Assert.Equal(204, (int)(await restarted.CreateClient().PostAsync("/_test/reset", null)).StatusCode);

        var client = restarted.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", ToolshedApp.AdminKey);
        Assert.StartsWith("2031-06-01T12:00:0", await AdminCreatedAtAsync(client));
    }

    private static async Task<string> AdminCreatedAtAsync(HttpClient client) =>
        (await (await client.GetAsync("/members/me")).ReadJsonAsync()).GetProperty("createdAt").GetString()!;

    private static async Task<string> IdAsync(HttpClient client) =>
        (await (await client.GetAsync("/members/me")).ReadJsonAsync()).GetProperty("id").GetString()!;
}

public class DisabledTestHookTests(ToolshedAppWithoutHooks app) : IClassFixture<ToolshedAppWithoutHooks>
{
    [Theory]
    [InlineData("POST", "/_test/reset")]
    [InlineData("DELETE", "/_test/clock")]
    [InlineData("PUT", "/_test/clock")]
    public async Task Hooks_give_404_when_test_hooks_is_not_1(string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = method == "PUT" ? JsonContent.Create(new { now = "2030-01-01T00:00:00Z" }) : null,
        };

        var response = await app.Anonymous().SendAsync(request);

        await response.ShouldBeProblemAsync(404, "not-found");
    }
}
