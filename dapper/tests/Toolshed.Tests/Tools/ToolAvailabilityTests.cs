using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Tools;

/// <summary>TOOL-8. Blocking intervals from reservations and loans are tested with those features.</summary>
public class ToolAvailabilityTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task Any_role_gets_the_busy_intervals()
    {
        var tool = await app.CreateToolAsync();
        var member = await app.CreateMemberAsync();

        var response = await app.As(member).GetAsync($"/tools/{tool.Id}/availability?from=2030-01-01&to=2030-01-31");

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Empty((await response.ReadJsonAsync()).GetProperty("busy").EnumerateArray());
    }

    [Fact]
    public async Task Retired_and_broken_tools_answer_too()
    {
        var tool = await app.CreateToolAsync(condition: "broken");
        await PatchToolTests.RetireAsync(app, tool);

        var response = await app.Admin().GetAsync($"/tools/{tool.Id}/availability?from=2030-01-01&to=2030-01-02");

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task Ninety_days_is_the_longest_range()
    {
        var tool = await app.CreateToolAsync();

        var response = await app.Admin().GetAsync($"/tools/{tool.Id}/availability?from=2030-01-01&to=2030-04-01");

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_tool_is_404_before_validation()
    {
        await (await app.Admin().GetAsync("/tools/nope/availability?from=bad")).ShouldBeProblemAsync(404, "not-found");
    }

    [Theory]
    [InlineData("", "from,to")]
    [InlineData("?from=2030-01-01", "to")]
    [InlineData("?to=2030-01-01", "from")]
    [InlineData("?from=2030-01-01&to=2030-01-01", "to")]
    [InlineData("?from=2030-01-02&to=2030-01-01", "to")]
    [InlineData("?from=2030-01-01&to=2030-04-02", "to")]
    [InlineData("?from=2030-02-30&to=2030-03-01", "from")]
    [InlineData("?from=2030-01-01&to=", "to")]
    [InlineData("?from=2030-01-01&from=2030-01-01&to=2030-01-02", "from")]
    [InlineData("?from=x&to=y", "from,to")]
    public async Task Invalid_ranges_are_keyed(string query, string keys)
    {
        var tool = await app.CreateToolAsync();

        var response = await app.Admin().GetAsync($"/tools/{tool.Id}/availability{query}");

        await CreateMemberTests.AssertValidationKeysAsync(response, keys.Split(','));
    }
}
