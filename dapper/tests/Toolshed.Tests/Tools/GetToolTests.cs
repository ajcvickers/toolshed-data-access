using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

public class GetToolTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task Any_role_gets_a_tool_with_its_etag()
    {
        var tool = await app.CreateToolAsync(tags: ["b", "a"], description: "d");
        var member = await app.CreateMemberAsync();

        var response = await app.As(member).GetAsync($"/tools/{tool.Id}");

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(tool.ETag, response.Headers.ETag!.Tag);
        var body = await response.ReadJsonAsync();
        Assert.Equal(tool.AssetTag, body.GetProperty("assetTag").GetString());
        Assert.Equal(["a", "b"], body.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("d", body.GetProperty("description").GetString());
    }

    [Fact]
    public async Task If_none_match_with_the_current_etag_gives_304()
    {
        var tool = await app.CreateToolAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, $"/tools/{tool.Id}");
        request.Headers.TryAddWithoutValidation("If-None-Match", tool.ETag);

        var response = await app.Admin().SendAsync(request);

        Assert.Equal(304, (int)response.StatusCode);
        Assert.Equal(tool.ETag, response.Headers.ETag!.Tag);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("W/{0}")]
    [InlineData("{0}, \"other\"")]
    [InlineData("\"other\"")]
    public async Task Any_other_if_none_match_gives_200_with_the_body(string template)
    {
        var tool = await app.CreateToolAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, $"/tools/{tool.Id}");
        request.Headers.TryAddWithoutValidation("If-None-Match", string.Format(template, tool.ETag));

        var response = await app.Admin().SendAsync(request);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(tool.Id, (await response.ReadJsonAsync()).GetProperty("id").GetString());
    }

    [Fact]
    public async Task If_none_match_ignores_surrounding_white_space()
    {
        var tool = await app.CreateToolAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, $"/tools/{tool.Id}");
        request.Headers.TryAddWithoutValidation("If-None-Match", " " + tool.ETag + " ");

        Assert.Equal(304, (int)(await app.Admin().SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("a.b~c_d-e")]
    [InlineData("%C3%A9")]
    public async Task Unknown_tools_give_404(string id)
    {
        await (await app.Admin().GetAsync($"/tools/{id}")).ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task A_very_long_id_gives_404()
    {
        await (await app.Admin().GetAsync("/tools/" + new string('x', 1990))).ShouldBeProblemAsync(404, "not-found");
    }
}
