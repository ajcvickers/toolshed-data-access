using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Tools;

public class PatchToolTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private Task<HttpResponseMessage> PatchAsync(TestTool tool, string json, string? ifMatch = "", HttpClient? client = null) =>
        (client ?? app.Admin()).PatchJsonAsync($"/tools/{tool.Id}", json, ifMatch == "" ? tool.ETag : ifMatch);

    [Theory]
    [InlineData("name", "\"  Ladder  \"", "\"Ladder\"")]
    [InlineData("description", "\"new text \"", "\"new text \"")]
    [InlineData("category", "\"ladders\"", "\"ladders\"")]
    [InlineData("tags", "[\"z\",\"a\",\"z\"]", "[\"a\",\"z\"]")]
    [InlineData("condition", "\"broken\"", "\"broken\"")]
    [InlineData("dailyFeeCents", "0", "0")]
    [InlineData("depositCents", "1000000.0", "1000000")]
    public async Task Each_property_can_be_patched_and_changes_the_etag(string property, string value, string expected)
    {
        var tool = await app.CreateToolAsync(tags: ["old"], description: "old");

        var response = await PatchAsync(tool, $$"""{"{{property}}":{{value}}}""");

        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        Assert.Equal(JsonDocument.Parse(expected).RootElement.ToString(), body.GetProperty(property).ToString());
        Assert.NotEqual(tool.ETag, response.Headers.ETag!.Tag);
        Assert.Equal(response.Headers.ETag.Tag, (await app.Admin().GetAsync($"/tools/{tool.Id}")).Headers.ETag!.Tag);
    }

    [Fact]
    public async Task The_asset_tag_can_be_patched_and_is_upper_cased()
    {
        var tool = await app.CreateToolAsync();
        var newTag = TestTools.NewAssetTag();

        var response = await PatchAsync(tool, $$"""{"assetTag":"{{newTag.ToLowerInvariant()}}"}""");

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(newTag, (await response.ReadJsonAsync()).GetProperty("assetTag").GetString());
        Assert.NotEqual(tool.ETag, response.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task A_null_description_removes_it()
    {
        var tool = await app.CreateToolAsync(description: "something");

        var response = await PatchAsync(tool, """{"description":null}""");

        Assert.Equal(200, (int)response.StatusCode);
        var body = await response.ReadJsonAsync();
        Assert.True(!body.TryGetProperty("description", out var d) || d.ValueKind == JsonValueKind.Null);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"name":"Cordless drill","category":"power-tools","tags":[],"condition":"good","dailyFeeCents":300,"depositCents":5000}""")]
    [InlineData("""{"id":"x","retired":true,"createdAt":"2000-01-01T00:00:00Z"}""")]
    public async Task A_patch_that_changes_nothing_keeps_the_etag(string json)
    {
        var tool = await app.CreateToolAsync();

        var response = await PatchAsync(tool, json);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(tool.ETag, response.Headers.ETag!.Tag);
        Assert.False((await response.ReadJsonAsync()).GetProperty("retired").GetBoolean());
    }

    [Fact]
    public async Task Null_is_invalid_for_every_property_but_description()
    {
        var tool = await app.CreateToolAsync();

        var response = await PatchAsync(tool,
            """{"assetTag":null,"name":null,"category":null,"tags":null,"condition":null,"dailyFeeCents":null,"depositCents":null,"description":null}""");

        await CreateMemberTests.AssertValidationKeysAsync(response,
            ["assetTag", "category", "condition", "dailyFeeCents", "depositCents", "name", "tags"]);
    }

    [Fact]
    public async Task Invalid_values_are_keyed()
    {
        var tool = await app.CreateToolAsync();

        var response = await PatchAsync(tool,
            """{"assetTag":"x","name":" ","category":"Garden","tags":["A"],"condition":"bad","dailyFeeCents":-1,"depositCents":1.5,"description":5}""");

        await CreateMemberTests.AssertValidationKeysAsync(response,
            ["assetTag", "category", "condition", "dailyFeeCents", "depositCents", "description", "name", "tags"]);
    }

    [Fact]
    public async Task Taking_another_active_tools_tag_is_a_conflict()
    {
        var other = await app.CreateToolAsync();
        var tool = await app.CreateToolAsync();

        var response = await PatchAsync(tool, $$"""{"assetTag":"{{other.AssetTag.ToLowerInvariant()}}"}""");

        await response.ShouldBeProblemAsync(409, "duplicate-asset-tag");
    }

    [Fact]
    public async Task Re_casing_its_own_tag_is_allowed()
    {
        var tool = await app.CreateToolAsync();

        var response = await PatchAsync(tool, $$"""{"assetTag":"{{tool.AssetTag.ToLowerInvariant()}}"}""");

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(tool.ETag, response.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task A_retired_tool_may_take_an_active_tools_tag()
    {
        var active = await app.CreateToolAsync();
        var retired = await app.CreateToolAsync();
        var etag = await RetireAsync(app, retired);

        var response = await app.Admin().PatchJsonAsync($"/tools/{retired.Id}", $$"""{"assetTag":"{{active.AssetTag}}"}""", etag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.True((await response.ReadJsonAsync()).GetProperty("retired").GetBoolean());
    }

    [Fact]
    public async Task Members_get_403_for_an_existing_tool_and_404_for_an_unknown_one()
    {
        var member = await app.CreateMemberAsync();
        var tool = await app.CreateToolAsync();

        await (await PatchAsync(tool, "{}", null, app.As(member))).ShouldBeProblemAsync(403, "forbidden");
        await (await app.As(member).PatchJsonAsync("/tools/nope", "{}", null)).ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task Suspended_staff_cannot_patch()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(staff.Id, "suspended");
        var tool = await app.CreateToolAsync();

        await (await PatchAsync(tool, "{}", null, app.As(staff))).ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task Preconditions_come_before_validation()
    {
        var tool = await app.CreateToolAsync();

        await (await PatchAsync(tool, "not json", null)).ShouldBeProblemAsync(428, "precondition-required");
        await (await PatchAsync(tool, """{"name":""}""", "\"stale\"")).ShouldBeProblemAsync(412, "precondition-failed");
        await (await PatchAsync(tool, "{}", "W/" + tool.ETag)).ShouldBeProblemAsync(412, "precondition-failed");
        await (await PatchAsync(tool, "[]")).ShouldBeProblemAsync(400, "validation");
    }

    [Fact]
    public async Task Unknown_tool_is_404_before_preconditions()
    {
        await (await app.Admin().PatchJsonAsync("/tools/" + new string('z', 1990), "{}", null)).ShouldBeProblemAsync(404, "not-found");
    }

    internal static async Task<string> RetireAsync(ToolshedApp app, TestTool tool)
    {
        var etag = (await app.Admin().GetAsync($"/tools/{tool.Id}")).Headers.ETag!.Tag;
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/tools/{tool.Id}");
        request.Headers.TryAddWithoutValidation("If-Match", etag);
        var response = await app.Admin().SendAsync(request);
        Assert.Equal(204, (int)response.StatusCode);
        return (await app.Admin().GetAsync($"/tools/{tool.Id}")).Headers.ETag!.Tag;
    }
}
