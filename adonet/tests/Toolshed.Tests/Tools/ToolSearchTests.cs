using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

public class ToolSearchTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private async Task<List<JsonElement>> WalkAsync(string query, int limit = 100, string key = ApiClient.AdminKey)
    {
        var items = new List<JsonElement>();
        string? cursor = null;
        do
        {
            var page = await Api.GetJsonAsync($"/tools?{query}&limit={limit}" + (cursor is null ? "" : $"&cursor={cursor}"), key);
            var next = page.GetProperty("nextCursor");
            cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
            items.AddRange(page.GetProperty("items").EnumerateArray());
        } while (cursor is not null);
        return items;
    }

    private static string[] Names(IEnumerable<JsonElement> tools) => tools.Select(t => t.GetProperty("name").GetString()!).ToArray();

    [Theory]
    [InlineData("%25", "50% off")]
    [InlineData("_", "snake_case")]
    [InlineData("*", "star*")]
    [InlineData("%5C", "back\\slash")]
    [InlineData("%27", "O'Brien")]
    [InlineData("%C3%89CLAIR", "éclair maker")]
    [InlineData("%20dr", "a dremel")]
    public async Task TOOL7_q_is_literal_case_insensitive_substring(string q, string name)
    {
        await Api.CreateToolAsync(new { name });
        await Api.CreateToolAsync(new { name = "Plain hammer" });

        Assert.Equal([name], Names(await WalkAsync($"q={q}")));
    }

    [Fact]
    public async Task TOOL7_q_matches_description_too()
    {
        await Api.CreateToolAsync(new { name = "Hammer", description = "Has a Fibreglass handle" });
        await Api.CreateToolAsync(new { name = "Saw" });

        Assert.Equal(["Hammer"], Names(await WalkAsync("q=fibreGLASS")));
    }

    [Fact]
    public async Task TOOL7_tag_all_of_condition_any_of_category_one()
    {
        await Api.CreateToolAsync(new { name = "A", tags = new[] { "x", "y" }, condition = "new", category = "garden" });
        await Api.CreateToolAsync(new { name = "B", tags = new[] { "x" }, condition = "worn", category = "garden" });
        await Api.CreateToolAsync(new { name = "C", tags = new[] { "x", "y" }, condition = "broken", category = "ladders" });

        Assert.Equal(["A", "C"], Names(await WalkAsync("tag=x&tag=y")));
        Assert.Equal(["A", "B"], Names(await WalkAsync("condition=new&condition=worn")));
        Assert.Equal(["A"], Names(await WalkAsync("category=garden&tag=y")));
    }

    [Fact]
    public async Task TOOL7_maxDailyFeeCents_is_inclusive_and_parsed()
    {
        await Api.CreateToolAsync(new { name = "Cheap", dailyFeeCents = 5 });
        await Api.CreateToolAsync(new { name = "Pricey", dailyFeeCents = 6 });

        Assert.Equal(["Cheap"], Names(await WalkAsync("maxDailyFeeCents=05")));
    }

    [Theory]
    [InlineData("category=garden&category=ladders", "category")]
    [InlineData("category=Garden", "category")]
    [InlineData("tag=BAD", "tag")]
    [InlineData("tag=ok&tag=", "tag")]
    [InlineData("condition=shiny", "condition")]
    [InlineData("maxDailyFeeCents=-1", "maxDailyFeeCents")]
    [InlineData("maxDailyFeeCents=abc", "maxDailyFeeCents")]
    [InlineData("maxDailyFeeCents=1.5", "maxDailyFeeCents")]
    [InlineData("maxDailyFeeCents=9007199254740992", "maxDailyFeeCents")]
    [InlineData("includeRetired=yes", "includeRetired")]
    [InlineData("sort=price", "sort")]
    [InlineData("sort=name&sort=name", "sort")]
    [InlineData("q=a&q=a&limit=0", "q", "limit")]
    public async Task TOOL7_invalid_parameters_are_keyed(string query, params string[] keys) =>
        await Problem.AssertValidationAsync(await Api.GetAsync($"/tools?{query}", ApiClient.AdminKey), keys);

    [Fact]
    public async Task TOOL7_retired_excluded_unless_staff_asks()
    {
        var tool = await Api.CreateToolAsync(new { name = "Old" });
        var id = tool.GetProperty("id").GetString();
        await Api.DeleteAsync($"/tools/{id}", ApiClient.AdminKey, ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{id}")));
        await Api.CreateToolAsync(new { name = "New" });
        var (_, staffKey) = await Api.CreateMemberAsync("staff");

        Assert.Equal(["New"], Names(await WalkAsync("")));
        Assert.Equal(["New", "Old"], Names(await WalkAsync("includeRetired=true", key: staffKey)));
        Assert.Equal(["New"], Names(await WalkAsync("includeRetired=false", key: staffKey)));
    }

    [Fact]
    public async Task TOOL7_member_asking_for_retired_is_403_even_when_repeated()
    {
        var (_, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.GetAsync("/tools?includeRetired=true", key), 403, "forbidden");
        await Problem.AssertAsync(await Api.GetAsync("/tools?includeRetired=false&includeRetired=true", key), 403, "forbidden");
        await Problem.AssertValidationAsync(await Api.GetAsync("/tools?includeRetired=false&includeRetired=false", key), "includeRetired");
        Assert.Equal(200, (int)(await Api.GetAsync("/tools?includeRetired=false", key)).StatusCode);
    }

    [Fact]
    public async Task TOOL7_sort_name_is_lowercase_code_point_order_with_id_tiebreak()
    {
        foreach (var name in new[] { "b", "B", "a", "Z", "é", "É" }) await Api.CreateToolAsync(new { name });

        var tools = await WalkAsync("", limit: 1);

        Assert.Equal(["a", "b", "b", "z", "é", "é"], Names(tools).Select(n => n.ToLowerInvariant()));
        var bIds = tools.Where(t => t.GetProperty("name").GetString()!.ToLowerInvariant() == "b").Select(t => t.GetProperty("id").GetString()).ToList();
        Assert.Equal(bIds.Order(StringComparer.Ordinal), bIds);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("-name")]
    [InlineData("dailyFeeCents")]
    [InlineData("-dailyFeeCents")]
    [InlineData("createdAt")]
    [InlineData("-createdAt")]
    public async Task TOOL7_every_sort_walks_in_order_with_ties_by_id(string sort)
    {
        // Two values per key, three tools each: plenty of ties in every direction.
        for (var i = 0; i < 6; i++)
            await Api.CreateToolAsync(new { name = i % 2 == 0 ? "Alpha" : "beta", dailyFeeCents = i % 2 == 0 ? 100 : 200 });

        var walked = await WalkAsync($"sort={sort}", limit: 1);
        var all = await WalkAsync($"sort={sort}", limit: 100);

        var descending = sort.StartsWith('-');
        Func<JsonElement, string> key = sort.TrimStart('-') switch
        {
            "name" => t => t.GetProperty("name").GetString()!.ToLowerInvariant(),
            "dailyFeeCents" => t => t.GetProperty("dailyFeeCents").GetInt64().ToString("D10"),
            _ => t => t.GetProperty("createdAt").GetString()!,
        };
        var ordered = descending
            ? all.OrderByDescending(key, StringComparer.Ordinal)
            : all.OrderBy(key, StringComparer.Ordinal);
        var expected = ordered.ThenBy(t => t.GetProperty("id").GetString(), StringComparer.Ordinal).Select(t => t.GetProperty("id").GetString());

        Assert.Equal(6, walked.Count);
        Assert.Equal(expected, walked.Select(t => t.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task PAGE3_explicit_default_sort_and_includeRetired_false_keep_cursor_valid()
    {
        await Api.CreateToolAsync();
        await Api.CreateToolAsync();
        var cursor = (await Api.GetJsonAsync("/tools?limit=1")).GetProperty("nextCursor").GetString();

        var response = await Api.GetAsync($"/tools?limit=1&sort=name&includeRetired=false&q=&cursor={cursor}", ApiClient.AdminKey);

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task PAGE3_cursor_with_different_sort_or_filter_is_invalid()
    {
        await Api.CreateToolAsync();
        await Api.CreateToolAsync();
        var cursor = (await Api.GetJsonAsync("/tools?limit=1")).GetProperty("nextCursor").GetString();

        await Problem.AssertAsync(await Api.GetAsync($"/tools?limit=1&sort=-name&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
        await Problem.AssertAsync(await Api.GetAsync($"/tools?limit=1&includeRetired=true&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
        await Problem.AssertAsync(await Api.GetAsync($"/tools?limit=1&maxDailyFeeCents=5&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
    }

    [Fact]
    public async Task PAGE3_cursor_from_another_endpoint_is_invalid()
    {
        await Api.CreateMemberAsync();
        var cursor = (await Api.GetJsonAsync("/members?limit=1")).GetProperty("nextCursor").GetString();

        await Problem.AssertAsync(await Api.GetAsync($"/tools?limit=1&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
    }

    [Fact]
    public async Task PAGE3_tag_order_and_duplicates_do_not_change_filter()
    {
        await Api.CreateToolAsync(new { tags = new[] { "a", "b" } });
        await Api.CreateToolAsync(new { tags = new[] { "a", "b" } });
        var cursor = (await Api.GetJsonAsync("/tools?limit=1&tag=a&tag=b")).GetProperty("nextCursor").GetString();

        Assert.Equal(200, (int)(await Api.GetAsync($"/tools?limit=1&tag=b&tag=a&tag=a&cursor={cursor}", ApiClient.AdminKey)).StatusCode);
    }
}
