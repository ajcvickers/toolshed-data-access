using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Tools;

public class ToolCoverageTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private static string[] Names(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();

    [Fact]
    public async Task TOOL8_loan_sorts_before_reservation_on_an_equal_interval()
    {
        var toolId = await ToolAsync();
        var (memberId, _) = await Api.CreateMemberAsync();
        await ApiClient.ExpectAsync(await WalkInAsync(toolId, memberId, Day(1)), 201);
        await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(3), Day(4));
        await MoveClockAsync("2030-03-04T09:00:00Z"); // the loan is overdue: it now blocks [day 0, day 4)

        var busy = (await Api.GetJsonAsync($"/tools/{toolId}/availability?from={Day(3)}&to={Day(4)}")).GetProperty("busy")
            .EnumerateArray().Select(b => (Str(b, "from"), Str(b, "to"), Str(b, "kind")));

        Assert.Equal([(Day(3), Day(4), "loan"), (Day(3), Day(4), "reservation")], busy);
    }

    [Fact]
    public async Task TOOL7_overdue_loan_blocks_the_available_filter_until_tomorrow()
    {
        var toolId = await ToolAsync(new { name = "Borrowed" });
        var (memberId, _) = await Api.CreateMemberAsync();
        await ApiClient.ExpectAsync(await WalkInAsync(toolId, memberId, Day(1)), 201);
        await MoveClockAsync("2030-03-04T09:00:00Z");

        Assert.Empty(Names(await Api.GetJsonAsync($"/tools?availableFrom={Day(3)}&availableTo={Day(4)}")));
        Assert.Equal(["Borrowed"], Names(await Api.GetJsonAsync($"/tools?availableFrom={Day(4)}&availableTo={Day(5)}")));
    }

    [Fact]
    public async Task TOOL7_available_filter_excludes_retired_tools_even_with_includeRetired()
    {
        var toolId = await ToolAsync();
        await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey, ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        Assert.Empty(Names(await Api.GetJsonAsync($"/tools?includeRetired=true&availableFrom={Day(1)}&availableTo={Day(2)}")));
    }

    [Fact]
    public async Task TOOL7_member_asking_for_retired_tools_is_403_before_validation()
    {
        var (_, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.GetAsync("/tools?includeRetired=true&sort=bad&limit=0", key), 403, "forbidden");
    }

    [Fact]
    public async Task PAGE3_tools_cursor_accepts_parsed_and_set_equivalent_filters_only()
    {
        for (var i = 0; i < 3; i++) await ToolAsync(new { dailyFeeCents = 5, condition = i % 2 == 0 ? "new" : "worn" });
        var cursor = (await Api.GetJsonAsync("/tools?limit=1&maxDailyFeeCents=5&condition=new&condition=worn"))
            .GetProperty("nextCursor").GetString();

        Assert.Equal(200, (int)(await Api.GetAsync(
            $"/tools?limit=1&maxDailyFeeCents=05&condition=worn&condition=new&condition=new&cursor={cursor}", ApiClient.AdminKey)).StatusCode);
        await Problem.AssertAsync(await Api.GetAsync(
            $"/tools?limit=1&maxDailyFeeCents=5&condition=new&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
    }

    [Fact]
    public async Task GEN8_tool_patch_precedence_from_404_to_409()
    {
        var toolId = ApiClient.Id(await Api.CreateToolAsync(new { assetTag = "PRC-0001" }));
        await Api.CreateToolAsync(new { assetTag = "PRC-0002" });
        var etag = ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}"));
        var (_, memberKey) = await Api.CreateMemberAsync();
        var (_, staffKey) = await Api.CreateMemberAsync("staff");
        var (suspendedId, suspendedKey) = await Api.CreateMemberAsync("staff");
        await Api.SuspendAsync(suspendedId);
        const string bad = """{"name": null}""";

        await Problem.AssertAsync(await Api.PatchAsync("/tools/missing", memberKey, rawBody: bad), 404, "not-found");
        await Problem.AssertAsync(await Api.PatchAsync($"/tools/{toolId}", memberKey, rawBody: bad), 403, "forbidden");
        await Problem.AssertAsync(await Api.PatchAsync($"/tools/{toolId}", suspendedKey, rawBody: bad), 403, "member-suspended");
        await Problem.AssertAsync(await Api.PatchAsync($"/tools/{toolId}", staffKey, rawBody: "not json"), 428, "precondition-required");
        await Problem.AssertAsync(await Api.PatchAsync($"/tools/{toolId}", staffKey, rawBody: bad,
            headers: ApiClient.IfMatch("W/" + etag["If-Match"])), 412, "precondition-failed");
        await Problem.AssertValidationAsync(await Api.PatchAsync($"/tools/{toolId}", staffKey, rawBody: bad, headers: etag), "name");
        await Problem.AssertAsync(await Api.PatchAsync($"/tools/{toolId}", staffKey, rawBody: """{"assetTag": "prc-0002"}""",
            headers: etag), 409, "duplicate-asset-tag");
    }

    [Theory]
    [InlineData("*")]
    [InlineData("W/{0}")]
    [InlineData("{0}, {0}")]
    public async Task ETAG2_tool_star_weak_and_list_if_match_are_412_and_ETAG3_give_200(string template)
    {
        var toolId = ApiClient.Id(await Api.CreateToolAsync());
        var value = string.Format(template, await Api.ETagOfAsync($"/tools/{toolId}"));

        await Problem.AssertAsync(await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { name = "X" },
            headers: ApiClient.IfMatch(value)), 412, "precondition-failed");
        await Problem.AssertAsync(await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey, ApiClient.IfMatch(value)),
            412, "precondition-failed");
        Assert.Equal(200, (int)(await Api.GetAsync($"/tools/{toolId}", ApiClient.AdminKey,
            new Dictionary<string, string> { ["If-None-Match"] = value })).StatusCode);
    }

    [Fact]
    public async Task TOOL1_create_etag_equals_get_etag_and_TOOL3_304_carries_it()
    {
        var response = await Api.PostAsync("/tools", ApiClient.AdminKey, ApiClient.ToolBody());
        var id = ApiClient.Id(await ApiClient.JsonAsync(response));
        var etag = response.Headers.ETag!.ToString();

        Assert.Equal(etag, await Api.ETagOfAsync($"/tools/{id}"));
        var notModified = await Api.GetAsync($"/tools/{id}", ApiClient.AdminKey, new Dictionary<string, string> { ["If-None-Match"] = etag });
        Assert.Equal(304, (int)notModified.StatusCode);
        Assert.Equal(etag, notModified.Headers.ETag!.ToString());
        Assert.Empty(await notModified.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task TOOL6_items_are_normalised_like_create_and_read_only_properties_ignored()
    {
        var item = ApiClient.ToolBody(new
        {
            assetTag = "imp-12345", name = "  Saw ", description = "  as is ", tags = new[] { "b", "a", "b" },
            retired = true, id = "mine", createdAt = "2000-01-01T00:00:00Z",
        });

        var tool = (await ApiClient.JsonAsync(await ApiClient.ExpectAsync(
            await Api.PostAsync("/tools/import", ApiClient.AdminKey, new { tools = new[] { item } }), 201))).GetProperty("items")[0];

        Assert.Equal("IMP-12345", Str(tool, "assetTag"));
        Assert.Equal("Saw", Str(tool, "name"));
        Assert.Equal("  as is ", Str(tool, "description"));
        Assert.Equal(["a", "b"], tool.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("good", Str(tool, "condition"));
        Assert.False(tool.GetProperty("retired").GetBoolean());
        Assert.NotEqual("mine", Str(tool, "id"));
        Assert.Equal(200, (int)(await Api.GetAsync($"/tools/{Str(tool, "id")}", ApiClient.AdminKey)).StatusCode);
    }

    [Fact]
    public async Task TOOL6_null_string_and_array_items_are_keyed_by_index_and_suspended_staff_is_refused()
    {
        await Problem.AssertValidationAsync(await Api.PostAsync("/tools/import", ApiClient.AdminKey,
            rawBody: """{"tools": [null, "x", []]}"""), "tools[0]", "tools[1]", "tools[2]");

        var (staffId, staffKey) = await Api.CreateMemberAsync("staff");
        await Api.SuspendAsync(staffId);
        await Problem.AssertAsync(await Api.PostAsync("/tools/import", staffKey, new { tools = new[] { ApiClient.ToolBody() } }),
            403, "member-suspended");
    }
}
