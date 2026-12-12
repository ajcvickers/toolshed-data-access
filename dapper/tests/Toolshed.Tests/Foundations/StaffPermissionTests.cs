using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Tools;

namespace Toolshed.Tests.Foundations;

/// <summary>What a staff caller (not only an admin) may do, where the spec draws the line at staff (AUTH-3, AUTH-6).</summary>
public class StaffPermissionTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task Staff_may_include_retired_tools()
    {
        var staff = await app.CreateMemberAsync("staff");
        var retired = await app.CreateToolAsync(name: $"retired {Guid.NewGuid():N}");
        await PatchToolTests.RetireAsync(app, retired);

        var response = await app.As(staff).GetAsync("/tools?includeRetired=true&limit=100");

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Contains((await response.ReadJsonAsync()).GetProperty("items").EnumerateArray(),
            tool => tool.GetProperty("id").GetString() == retired.Id);
    }

    [Fact]
    public async Task Staff_may_rotate_their_own_key()
    {
        var staff = await app.CreateMemberAsync("staff");

        var response = await app.As(staff).PostAsync($"/members/{staff.Id}/api-key", null);

        Assert.Equal(200, (int)response.StatusCode);
        var newKey = (await response.ReadJsonAsync()).GetProperty("apiKey").GetString()!;
        Assert.Equal(200, (int)(await app.WithKey(newKey).GetAsync("/members/me")).StatusCode);
    }
}
