using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Toolshed.Api.Infrastructure;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Ops;

public class TestHookTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private static readonly DateTimeOffset May1 = DateTimeOffset.Parse("2031-05-01T00:00:00Z");

    [Fact]
    public async Task OPS3_reset_recreates_admin_with_createdAt_at_clock()
    {
        await StartAtAsync("2030-01-10T09:00:00Z");

        var me = await ApiClient.JsonAsync(await Api.GetAsync("/members/me", ApiClient.AdminKey));

        Assert.StartsWith("2030-01-10T09:00:0", me.GetProperty("createdAt").GetString());
    }

    [Fact]
    public async Task OPS3_set_clock_advances_in_real_time()
    {
        await Api.SetClockAsync(May1);

        var clock = Fixture.Services.GetRequiredService<AppClock>();
        Assert.InRange(clock.Now, May1, May1.AddSeconds(30));
        Assert.Equal(new DateOnly(2031, 5, 1), clock.Today);
        Assert.Equal(0, clock.Now.Ticks % TimeSpan.TicksPerSecond);
    }

    [Fact]
    public async Task GEN1_set_clock_media_type_letter_case_does_not_matter()
    {
        // v0.10 C-15.
        var response = await Api.SendAsync(HttpMethod.Put, "/_test/clock", json: new { now = "2031-05-01T00:00:00Z" },
            contentType: "APPLICATION/JSON");

        Assert.Equal(204, (int)response.StatusCode);
        Assert.Equal(new DateOnly(2031, 5, 1), Fixture.Services.GetRequiredService<AppClock>().Today);
    }

    [Theory]
    [InlineData("""{"now": "yesterday"}""")]
    [InlineData("""{"now": 5}""")]
    [InlineData("""{}""")]
    public async Task OPS3_set_clock_with_an_invalid_value_is_validation_and_keeps_the_clock(string body)
    {
        await Api.SetClockAsync(May1);

        await Problem.AssertValidationAsync(await Api.PutAsync("/_test/clock", rawBody: body), "now");

        Assert.InRange(Fixture.Services.GetRequiredService<AppClock>().Now, May1, May1.AddSeconds(30));
    }

    [Fact]
    public async Task OPS3_set_clock_survives_restart()
    {
        await Api.SetClockAsync(May1);

        await Fixture.RestartAsync();

        Assert.InRange(Fixture.Services.GetRequiredService<AppClock>().Now, May1, May1.AddSeconds(30));
    }

    [Fact]
    public async Task OPS3_delete_clock_returns_to_real_time()
    {
        await Api.SetClockAsync(May1);

        await Api.ClearClockAsync();

        var now = Fixture.Services.GetRequiredService<AppClock>().Now;
        Assert.InRange(now, DateTimeOffset.UtcNow.AddSeconds(-30), DateTimeOffset.UtcNow.AddSeconds(30));
    }

    [Fact]
    public async Task OPS3_hooks_need_no_auth_and_ignore_authorization_header()
    {
        var response = await Api.PostAsync("/_test/reset", apiKey: "junk");

        Assert.Equal(204, (int)response.StatusCode);
    }

    [Fact]
    public async Task OPS3_reset_deletes_data_and_recreates_one_admin()
    {
        await ExecAsync("""
            INSERT INTO members (id, email, display_name, role, status, api_key_hash, version, created_at)
            VALUES ('x', 'x@example.com', 'X', 'member', 'active', 'hash', 1, now())
            """);
        // The API can't change the admin's role or status (MEM-7), so tamper with the row directly.
        await ExecAsync("UPDATE members SET display_name = 'Boss', role = 'member', status = 'suspended' WHERE is_builtin_admin");

        await Api.ResetAsync();

        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM members"));
        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM members WHERE is_builtin_admin AND email = 'admin@toolshed.local'"));
        Assert.Equal(Ids.HashKey(ApiClient.AdminKey), await ScalarAsync("SELECT api_key_hash FROM members"));
        // v0.10 C-18.
        var admin = await Api.GetJsonAsync("/members/me");
        Assert.Equal("Administrator", admin.GetProperty("displayName").GetString());
        Assert.Equal("admin", admin.GetProperty("role").GetString());
        Assert.Equal("active", admin.GetProperty("status").GetString());
    }

    [Fact]
    public async Task OPS2_migrations_are_not_reapplied_on_restart()
    {
        var before = await ScalarAsync("SELECT count(*) FROM schema_migrations");

        await Fixture.RestartAsync();

        Assert.Equal(before, await ScalarAsync("SELECT count(*) FROM schema_migrations"));
        Assert.True((long)before! >= 1);
    }

    [Fact]
    public async Task AUTH2_admin_not_recreated_on_restart_when_members_exist()
    {
        await ExecAsync("UPDATE members SET api_key_hash = 'rotated'");

        await Fixture.RestartAsync();

        Assert.Equal(1L, await ScalarAsync("SELECT count(*) FROM members"));
        Assert.Equal("rotated", await ScalarAsync("SELECT api_key_hash FROM members"));
    }

    private Task<object?> ScalarAsync(string sql) => Fixture.ScalarAsync(sql);

    private Task ExecAsync(string sql) => Fixture.ExecAsync(sql);
}

public sealed class NoTestHooksFixture : ApiFixture
{
    public override ValueTask InitializeAsync()
    {
        Set("TEST_HOOKS", "0");
        return base.InitializeAsync();
    }
}

public class TestHooksDisabledTests(NoTestHooksFixture fixture) : IClassFixture<NoTestHooksFixture>
{
    private readonly ApiClient _api = new(fixture.CreateClient);

    [Theory]
    [InlineData("POST", "/_test/reset")]
    [InlineData("DELETE", "/_test/clock")]
    [InlineData("PUT", "/_test/clock")]
    public async Task OPS3_hooks_are_404_when_TEST_HOOKS_is_not_1(string method, string path)
    {
        var response = await _api.SendAsync(new HttpMethod(method), path, json: new { now = "2030-01-01T00:00:00Z" });

        await Problem.AssertAsync(response, 404, "not-found");
    }
}
