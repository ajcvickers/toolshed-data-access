using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Tools;

public class ImportToolsTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private static string Item(string? assetTag = null, string name = "Rake", string extra = "") =>
        $$"""{"assetTag":"{{assetTag ?? TestTools.NewAssetTag()}}","name":"{{name}}","category":"garden","dailyFeeCents":100,"depositCents":1000{{extra}}}""";

    private Task<HttpResponseMessage> ImportAsync(string json, HttpClient? client = null) =>
        (client ?? app.Admin()).SendJsonAsync(HttpMethod.Post, "/tools/import", json);

    private Task<HttpResponseMessage> ImportItemsAsync(params string[] items) => ImportAsync($$"""{"tools":[{{string.Join(",", items)}}]}""");

    private async Task<bool> TagIsFreeAsync(string tag)
    {
        var probe = await app.Admin().SendJsonAsync(HttpMethod.Post, "/tools", Item(tag));
        return (int)probe.StatusCode == 201;
    }

    [Fact]
    public async Task Valid_tools_are_created_in_input_order()
    {
        var tags = new[] { TestTools.NewAssetTag(), TestTools.NewAssetTag(), TestTools.NewAssetTag() };

        var response = await ImportItemsAsync(Item(tags[0], "First"), Item(tags[1].ToLowerInvariant(), "  Second  ", ""","tags":["b","a"]"""), Item(tags[2], "Third"));

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Null(response.Headers.Location);
        var items = (await response.ReadJsonAsync()).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["First", "Second", "Third"], items.Select(i => i.GetProperty("name").GetString()));
        Assert.Equal(tags, items.Select(i => i.GetProperty("assetTag").GetString()));
        Assert.Equal(["a", "b"], items[1].GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        foreach (var item in items)
        {
            var get = await app.Admin().GetAsync($"/tools/{item.GetProperty("id").GetString()}");
            Assert.Equal(200, (int)get.StatusCode);
            Assert.Equal(item.ToString(), (await get.ReadJsonAsync()).ToString());
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"tools":null}""")]
    [InlineData("""{"tools":{}}""")]
    [InlineData("""{"tools":"x"}""")]
    [InlineData("""{"tools":[]}""")]
    public async Task A_missing_or_empty_tools_array_is_keyed_tools(string json)
    {
        await CreateMemberTests.AssertValidationKeysAsync(await ImportAsync(json), ["tools"]);
    }

    [Fact]
    public async Task More_than_500_items_is_keyed_tools_only()
    {
        var items = Enumerable.Range(0, 501).Select(_ => "1");

        await CreateMemberTests.AssertValidationKeysAsync(await ImportAsync($$"""{"tools":[{{string.Join(",", items)}}]}"""), ["tools"]);
    }

    [Fact]
    public async Task Exactly_500_items_are_imported()
    {
        var response = await ImportItemsAsync(Enumerable.Range(0, 500).Select(i => Item($"IMP-{i:D6}", $"Tool {i}")).ToArray());

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(500, (await response.ReadJsonAsync()).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Items_that_are_not_objects_are_keyed_by_index()
    {
        var response = await ImportItemsAsync("1", Item(), "\"x\"", "null", "[]");

        await CreateMemberTests.AssertValidationKeysAsync(response, ["tools[0]", "tools[2]", "tools[3]", "tools[4]"]);
    }

    [Fact]
    public async Task Item_properties_are_keyed_with_their_index()
    {
        var valid = TestTools.NewAssetTag();

        var response = await ImportItemsAsync(
            Item(valid),
            Item(name: " ", extra: ""","tags":["A"]"""),
            """{"assetTag":"AB-12","name":"x","category":"garden","dailyFeeCents":-1}""");

        await CreateMemberTests.AssertValidationKeysAsync(response,
            ["tools[1].name", "tools[1].tags", "tools[2].assetTag", "tools[2].dailyFeeCents", "tools[2].depositCents"]);
        Assert.True(await TagIsFreeAsync(valid), "nothing is created when any item is invalid");
    }

    [Fact]
    public async Task Every_occurrence_of_a_repeated_tag_is_keyed()
    {
        var tag = TestTools.NewAssetTag();
        var other = TestTools.NewAssetTag();

        var response = await ImportItemsAsync(Item(tag), Item(other), Item(tag.ToLowerInvariant()), Item(tag));

        await CreateMemberTests.AssertValidationKeysAsync(response, ["tools[0].assetTag", "tools[2].assetTag", "tools[3].assetTag"]);
        Assert.True(await TagIsFreeAsync(other));
    }

    [Fact]
    public async Task Repeated_invalid_tags_are_keyed_only_for_the_pattern()
    {
        var response = await ImportItemsAsync(Item("bad"), Item("bad"));

        var problem = await response.ShouldBeProblemAsync(400, "validation");
        var errors = problem.GetProperty("errors");
        Assert.Equal(["tools[0].assetTag", "tools[1].assetTag"], errors.EnumerateObject().Select(p => p.Name).Order());
        Assert.Single(errors.GetProperty("tools[0].assetTag").EnumerateArray());
    }

    [Fact]
    public async Task A_tag_held_by_an_active_tool_is_keyed()
    {
        var existing = await app.CreateToolAsync();

        var response = await ImportItemsAsync(Item(), Item(existing.AssetTag.ToLowerInvariant()));

        await CreateMemberTests.AssertValidationKeysAsync(response, ["tools[1].assetTag"]);
    }

    [Fact]
    public async Task A_tag_held_only_by_a_retired_tool_is_accepted()
    {
        var retired = await app.CreateToolAsync();
        await PatchToolTests.RetireAsync(app, retired);

        var response = await ImportItemsAsync(Item(retired.AssetTag));

        Assert.Equal(201, (int)response.StatusCode);
    }

    [Fact]
    public async Task Members_are_forbidden_and_suspended_staff_stopped()
    {
        var member = await app.CreateMemberAsync();
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(staff.Id, "suspended");

        await (await ImportAsync("{}", app.As(member))).ShouldBeProblemAsync(403, "forbidden");
        await (await ImportAsync("{}", app.As(staff))).ShouldBeProblemAsync(403, "member-suspended");
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    public async Task A_body_that_is_not_an_object_is_a_validation_error(string json)
    {
        var problem = await (await ImportAsync(json)).ShouldBeProblemAsync(400, "validation");
        Assert.Equal(JsonValueKind.Object, problem.GetProperty("errors").ValueKind);
    }
}
