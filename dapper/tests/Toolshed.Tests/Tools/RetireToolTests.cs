using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

public class RetireToolTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private Task<HttpResponseMessage> DeleteAsync(string id, string? ifMatch, HttpClient? client = null, HttpContent? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/tools/{id}") { Content = body };
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return (client ?? app.Admin()).SendAsync(request);
    }

    [Fact]
    public async Task Delete_retires_the_tool()
    {
        var tool = await app.CreateToolAsync();
        var staff = await app.CreateMemberAsync("staff");

        var response = await DeleteAsync(tool.Id, tool.ETag, app.As(staff), new StringContent("not json"));

        Assert.Equal(204, (int)response.StatusCode);
        var after = await app.Admin().GetAsync($"/tools/{tool.Id}");
        Assert.True((await after.ReadJsonAsync()).GetProperty("retired").GetBoolean());
        Assert.NotEqual(tool.ETag, after.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task Retiring_a_retired_tool_is_204_and_keeps_the_etag()
    {
        var tool = await app.CreateToolAsync();
        var etag = await PatchToolTests.RetireAsync(app, tool);

        Assert.Equal(204, (int)(await DeleteAsync(tool.Id, etag)).StatusCode);

        Assert.Equal(etag, (await app.Admin().GetAsync($"/tools/{tool.Id}")).Headers.ETag!.Tag);
        await (await DeleteAsync(tool.Id, null)).ShouldBeProblemAsync(428, "precondition-required");
        await (await DeleteAsync(tool.Id, tool.ETag)).ShouldBeProblemAsync(412, "precondition-failed");
    }

    [Fact]
    public async Task Delete_needs_a_matching_if_match()
    {
        var tool = await app.CreateToolAsync();

        await (await DeleteAsync(tool.Id, null)).ShouldBeProblemAsync(428, "precondition-required");
        await (await DeleteAsync(tool.Id, "*")).ShouldBeProblemAsync(412, "precondition-failed");
        Assert.False((await (await app.Admin().GetAsync($"/tools/{tool.Id}")).ReadJsonAsync()).GetProperty("retired").GetBoolean());
    }

    [Fact]
    public async Task Members_are_forbidden_and_unknown_tools_are_404()
    {
        var member = await app.CreateMemberAsync();
        var tool = await app.CreateToolAsync();

        await (await DeleteAsync(tool.Id, tool.ETag, app.As(member))).ShouldBeProblemAsync(403, "forbidden");
        await (await DeleteAsync("nope", null, app.As(member))).ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task Suspended_staff_cannot_retire()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(staff.Id, "suspended");
        var tool = await app.CreateToolAsync();

        await (await DeleteAsync(tool.Id, null, app.As(staff))).ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task A_retired_tools_tag_can_be_reused()
    {
        var tool = await app.CreateToolAsync();
        await PatchToolTests.RetireAsync(app, tool);

        var reuse = await app.Admin().PostAsJsonAsync("/tools", new
        {
            assetTag = tool.AssetTag.ToLowerInvariant(), name = "Again", category = "other", dailyFeeCents = 1, depositCents = 1,
        });

        Assert.Equal(201, (int)reuse.StatusCode);
    }

    [Fact]
    public async Task A_retired_tool_can_be_patched()
    {
        var tool = await app.CreateToolAsync();
        var etag = await PatchToolTests.RetireAsync(app, tool);

        var response = await app.Admin().PatchJsonAsync($"/tools/{tool.Id}", """{"name":"Old drill"}""", etag);

        Assert.Equal(200, (int)response.StatusCode);
    }
}
