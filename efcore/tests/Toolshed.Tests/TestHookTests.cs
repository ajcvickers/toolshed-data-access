using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Globalization;
using Toolshed.Tests.Support;

namespace Toolshed.Tests;

public class TestHookTests(ApiFixture fixture) : ApiTest(fixture)
{
    private async Task<DateTimeOffset> AdminCreatedAt() =>
        DateTimeOffset.Parse((await Api.Get("/members/me")).Str("createdAt"), CultureInfo.InvariantCulture);

    [Fact]
    public async Task OPS_3_reset_recreates_admin_with_clock()
    {
        await Api.ResetAsync("2030-05-05T05:05:05Z");
        Assert.Equal("2030-05-05T05:05:05Z", (await Api.Get("/members/me")).Str("createdAt"));
    }

    [Fact]
    public async Task OPS_3_clock_advances_in_real_time()
    {
        await Api.SetClockAsync("2030-05-05T05:05:05Z");
        await Task.Delay(1200);
        await Api.Post("/_test/reset", key: null);
        Assert.True(await AdminCreatedAt() >= DateTimeOffset.Parse("2030-05-05T05:05:06Z", CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task OPS_3_clock_survives_restart()
    {
        await Api.SetClockAsync("2031-01-01T00:00:00Z");
        await Fixture.RestartAsync();
        await Api.Post("/_test/reset", key: null);
        var createdAt = await AdminCreatedAt();
        Assert.InRange(createdAt, DateTimeOffset.Parse("2031-01-01T00:00:00Z", CultureInfo.InvariantCulture), DateTimeOffset.Parse("2031-01-01T00:01:00Z", CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task OPS_3_hooks_404_when_disabled()
    {
        using var variant = Fixture.CreateVariant("0");
        var client = new Support.Api(ApiFixture.CreateClient(variant));
        var r = await client.Put("/_test/clock", new { now = "2030-01-01T00:00:00Z" }, key: null);
        Assert.Equal(404, r.Status);
        Assert.Equal("not-found", r.ProblemType);
        Assert.Equal(404, (await client.Post("/_test/reset", key: null)).Status);
    }

    [Fact]
    public async Task OPS_3_delete_clock_returns_to_real_time()
    {
        await Api.ClearClockAsync();
        await Api.Post("/_test/reset", key: null);
        var createdAt = await AdminCreatedAt();
        Assert.InRange(createdAt, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task OPS_3_unknown_test_hook_with_dotted_name_is_404_problem()
    {
        var r = await Api.Raw(HttpMethod.Post, "/_test/reset.json", null, key: null);
        Assert.Equal(404, r.Status);
        Assert.Equal("not-found", r.ProblemType);
    }

    [Fact]
    public async Task OPS_2_the_schema_is_created_on_startup_and_a_restart_upgrades_nothing()
    {
        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Toolshed.Api.Data.ToolshedDb>();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
        }
        var tool = await Api.NewToolAsync();
        await Fixture.RestartAsync(); // migrating an up-to-date database again keeps the data
        Assert.Equal(200, (await Api.Get($"/tools/{tool.Id}")).Status);
    }
}
