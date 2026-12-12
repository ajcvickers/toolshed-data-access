using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

public class ToolImportTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private Task<HttpResponseMessage> ImportAsync(object body, string key = ApiClient.AdminKey) =>
        Api.PostAsync("/tools/import", key, body);

    private async Task<long> ToolCountAsync() =>
        (await Api.GetJsonAsync("/tools?includeRetired=true&limit=100")).GetProperty("items").GetArrayLength();

    [Fact]
    public async Task TOOL6_import_creates_all_in_input_order_without_location()
    {
        var bodies = Enumerable.Range(0, 3).Select(i => ApiClient.ToolBody(new { name = $"Item {i}" })).ToArray();

        var response = await ImportAsync(new { tools = bodies });

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Null(response.Headers.Location);
        var items = (await ApiClient.JsonAsync(response)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["Item 0", "Item 1", "Item 2"], items.Select(i => i.GetProperty("name").GetString()));
        Assert.All(items, i => Assert.Equal(200, (int)Api.GetAsync($"/tools/{i.GetProperty("id").GetString()}", ApiClient.AdminKey).Result.StatusCode));
    }

    [Fact]
    public async Task TOOL6_invalid_items_are_keyed_by_index_and_nothing_is_created()
    {
        await Api.CreateToolAsync(new { assetTag = "EXT-0001" });
        var before = await ToolCountAsync();
        var tools = new object[]
        {
            ApiClient.ToolBody(),
            ApiClient.ToolBody(new { name = "  " }),
            5,
            ApiClient.ToolBody(new { assetTag = "ab-0001" }),
            ApiClient.ToolBody(new { assetTag = "AB-0001" }),
            ApiClient.ToolBody(new { assetTag = "ext-0001" }),
            ApiClient.ToolBody(new { dailyFeeCents = -5, tags = new[] { "BAD" } }),
        };

        var response = await ImportAsync(new { tools });

        await Problem.AssertValidationAsync(response,
            "tools[1].name", "tools[2]", "tools[3].assetTag", "tools[4].assetTag", "tools[5].assetTag",
            "tools[6].dailyFeeCents", "tools[6].tags");
        Assert.Equal(before, await ToolCountAsync());
    }

    [Fact]
    public async Task TOOL6_retired_tools_tags_do_not_count_as_existing()
    {
        var tool = await Api.CreateToolAsync(new { assetTag = "RET-0001" });
        var id = tool.GetProperty("id").GetString();
        await Api.DeleteAsync($"/tools/{id}", ApiClient.AdminKey, ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{id}")));

        var response = await ImportAsync(new { tools = new[] { ApiClient.ToolBody(new { assetTag = "ret-0001" }) } });

        Assert.Equal(201, (int)response.StatusCode);
    }

    [Fact]
    public async Task TOOL6_tags_not_matching_the_pattern_are_not_duplicates()
    {
        var tools = new[] { ApiClient.ToolBody(new { assetTag = "bad" }), ApiClient.ToolBody(new { assetTag = "BAD" }) };

        await Problem.AssertValidationAsync(await ImportAsync(new { tools }), "tools[0].assetTag", "tools[1].assetTag");
    }

    public static TheoryData<string> BadToolsValues() => new()
    {
        "{}",
        """{"tools": null}""",
        """{"tools": {}}""",
        """{"tools": "x"}""",
        """{"tools": []}""",
        "{\"tools\": [" + string.Join(",", Enumerable.Repeat("1", 501)) + "]}",
    };

    [Theory]
    [MemberData(nameof(BadToolsValues))]
    public async Task TOOL6_bad_tools_value_is_keyed_tools_only(string body) =>
        await Problem.AssertValidationAsync(await Api.PostAsync("/tools/import", ApiClient.AdminKey, rawBody: body), "tools");

    [Fact]
    public async Task TOOL6_member_is_403()
    {
        var (_, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await ImportAsync(new { tools = new[] { ApiClient.ToolBody() } }, key), 403, "forbidden");
    }

    [Fact]
    public async Task GEN1_import_body_of_about_5_MiB_is_accepted()
    {
        // Raw UTF-8 (4 bytes per emoji): 500 tools with 2000-code-point descriptions is about 4 MB.
        var description = string.Concat(Enumerable.Repeat("😀", 2000));
        var items = Enumerable.Range(0, 500).Select(_ =>
            JsonSerializer.Serialize(ApiClient.ToolBody()).TrimEnd('}') + $",\"description\":\"{description}\"}}");
        var json = "{\"tools\":[" + string.Join(",", items) + "]}";
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(json), 4_000_000, 5 * 1024 * 1024);

        var response = await Api.PostAsync("/tools/import", ApiClient.AdminKey, rawBody: json);

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(500, (await ApiClient.JsonAsync(response)).GetProperty("items").GetArrayLength());
    }
}
