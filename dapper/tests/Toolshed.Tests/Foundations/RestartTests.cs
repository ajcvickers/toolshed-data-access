using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Foundations;

/// <summary>OPS-3 (the set clock runs in real time, also across a restart) and AUTH-2 (a rotated admin key survives a restart).</summary>
public class RestartTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private static readonly DateTime SetTo = new(2031, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    public async Task InitializeAsync()
    {
        await app.ClearClockAsync();
        await app.ResetAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static HttpClient Client(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string? key = ToolshedApp.AdminKey)
    {
        var client = host.CreateClient();
        if (key is not null) client.DefaultRequestHeaders.Authorization = new("Bearer", key);
        return client;
    }

    /// <summary>Resets through <paramref name="client"/> and returns the new admin's createdAt: the clock at the reset.</summary>
    private static async Task<DateTime> ClockViaResetAsync(HttpClient client, HttpClient anonymous)
    {
        Assert.Equal(204, (int)(await anonymous.PostAsync("/_test/reset", null)).StatusCode);
        var me = await (await client.GetAsync("/members/me")).ReadJsonAsync();
        return DateTime.Parse(me.GetProperty("createdAt").GetString()!).ToUniversalTime();
    }

    [Fact]
    public async Task A_set_clock_advances_in_real_time()
    {
        await app.SetClockAsync(SetTo);
        await Task.Delay(TimeSpan.FromMilliseconds(1500));

        var now = await ClockViaResetAsync(app.Admin(), app.Anonymous());

        Assert.InRange(now, SetTo.AddSeconds(1), SetTo.AddMinutes(1));
    }

    [Fact]
    public async Task A_set_clock_keeps_running_across_a_restart()
    {
        await app.SetClockAsync(SetTo);
        await Task.Delay(TimeSpan.FromMilliseconds(1500));

        await using var restarted = app.WithWebHostBuilder(_ => { });
        var now = await ClockViaResetAsync(Client(restarted), Client(restarted, key: null));

        Assert.InRange(now, SetTo.AddSeconds(1), SetTo.AddMinutes(1));
    }

    [Fact]
    public async Task A_rotated_admin_key_survives_a_restart()
    {
        var rotated = await app.Admin().PostAsync($"/members/{(await (await app.Admin().GetAsync("/members/me")).ReadJsonAsync()).GetProperty("id").GetString()}/api-key", null);
        var newKey = (await rotated.ReadJsonAsync()).GetProperty("apiKey").GetString()!;

        await using var restarted = app.WithWebHostBuilder(_ => { });

        Assert.Equal(200, (int)(await Client(restarted, newKey).GetAsync("/members/me")).StatusCode);
        Assert.Equal(401, (int)(await Client(restarted).GetAsync("/members/me")).StatusCode);
        await Client(restarted, key: null).PostAsync("/_test/reset", null); // restore the configured key for the class
    }
}
