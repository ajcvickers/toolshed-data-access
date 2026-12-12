using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Tools;

/// <summary>TOOL-7. Every test starts from a reset with the same tools.</summary>
public class SearchToolsTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private readonly Dictionary<string, string> _ids = new();
    private TestMember _member = null!;

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        _member = await app.CreateMemberAsync();
        await AddAsync("apple", "apple", "garden", ["a", "b"], "good", 100, """Has 100% _wild_ * \ 'quotes'""");
        await AddAsync("Banana", "Banana", "power-tools", ["a"], "worn", 300, null);
        await AddAsync("BANANA", "BANANA", "power-tools", ["a"], "worn", 300, null);
        await AddAsync("cherry", "cherry", "garden", ["b"], "new", 200, "PLAIN text");
        await AddAsync("drill", "Drill broken", "power-tools", [], "broken", 50, null);
        var elder = await AddAsync("elder", "Elder ladder", "ladders", ["a", "b"], "good", 100, null);
        await PatchToolTests.RetireAsync(app, elder);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<TestTool> AddAsync(string key, string name, string category, string[] tags, string condition, long fee, string? description)
    {
        var tool = await app.CreateToolAsync(name: name, category: category, tags: tags, condition: condition,
            dailyFeeCents: fee, description: description);
        _ids[key] = tool.Id;
        return tool;
    }

    private async Task<(List<JsonElement> Items, string? NextCursor)> SearchAsync(string query, HttpClient? client = null)
    {
        var response = await (client ?? app.Admin()).GetAsync("/tools" + query);
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        var next = body.GetProperty("nextCursor");
        return (body.GetProperty("items").EnumerateArray().ToList(), next.ValueKind == JsonValueKind.Null ? null : next.GetString());
    }

    private async Task<List<string>> KeysAsync(string query, HttpClient? client = null)
    {
        var byId = _ids.ToDictionary(p => p.Value, p => p.Key);
        return (await SearchAsync(query, client)).Items.Select(i => byId[i.GetProperty("id").GetString()!]).ToList();
    }

    private static string Id(JsonElement item) => item.GetProperty("id").GetString()!;

    [Fact]
    public async Task By_default_every_role_sees_tools_that_are_not_retired_sorted_by_name()
    {
        var keys = await KeysAsync("", app.As(_member));

        // Name order compares lower-cased names; "Banana" and "BANANA" tie and are ordered by id.
        var bananas = new[] { _ids["Banana"], _ids["BANANA"] }.Order(StringComparer.Ordinal)
            .Select(id => _ids.Single(p => p.Value == id).Key);
        Assert.Equal(["apple", .. bananas, "cherry", "drill"], keys);
    }

    [Fact]
    public async Task Items_are_full_tool_resources()
    {
        var (items, next) = await SearchAsync("?q=cherry");

        Assert.Null(next);
        var cherry = Assert.Single(items);
        Assert.Equal("PLAIN text", cherry.GetProperty("description").GetString());
        Assert.Equal(["b"], cherry.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(200, cherry.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal(5000, cherry.GetProperty("depositCents").GetInt64());
        Assert.Equal("new", cherry.GetProperty("condition").GetString());
        Assert.False(cherry.GetProperty("retired").GetBoolean());
        Assert.True(cherry.TryGetProperty("createdAt", out _));
        Assert.True(cherry.TryGetProperty("assetTag", out _));
    }

    [Theory]
    [InlineData("?q=AN", "Banana,BANANA")]
    [InlineData("?q=plain", "cherry")]
    [InlineData("?q=%25", "apple")]
    [InlineData("?q=_", "apple")]
    [InlineData("?q=%2A", "apple")]
    [InlineData("?q=%5C", "apple")]
    [InlineData("?q=%27quotes%27", "apple")]
    [InlineData("?q=%20", "apple,cherry,drill")]
    [InlineData("?q=ladder", "")]
    [InlineData("?category=garden", "apple,cherry")]
    [InlineData("?tag=a", "apple,Banana,BANANA")]
    [InlineData("?tag=a&tag=b", "apple")]
    [InlineData("?tag=b&tag=a&tag=b", "apple")]
    [InlineData("?condition=new&condition=worn", "Banana,BANANA,cherry")]
    [InlineData("?maxDailyFeeCents=0100", "apple,drill")]
    [InlineData("?maxDailyFeeCents=0", "")]
    [InlineData("?category=power-tools&maxDailyFeeCents=100", "drill")]
    [InlineData("?includeRetired=true", "apple,Banana,BANANA,cherry,drill,elder")]
    [InlineData("?includeRetired=false", "apple,Banana,BANANA,cherry,drill")]
    [InlineData("?includeRetired=true&category=ladders", "elder")]
    [InlineData("?availableFrom=2030-01-01&availableTo=2030-01-02", "apple,Banana,BANANA,cherry")]
    [InlineData("?availableFrom=2030-01-01&availableTo=2030-01-02&includeRetired=true", "apple,Banana,BANANA,cherry")]
    public async Task Filters_combine_with_and(string query, string expected)
    {
        var keys = await KeysAsync(query);

        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(), keys.Order());
    }

    [Theory]
    [InlineData("?includeRetired=true")]
    [InlineData("?includeRetired=false&includeRetired=true")]
    [InlineData("?includeRetired=true&limit=0")]
    public async Task Members_may_not_include_retired_tools(string query)
    {
        var response = await app.As(_member).GetAsync("/tools" + query);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Members_may_send_include_retired_false()
    {
        Assert.Equal(5, (await SearchAsync("?includeRetired=false", app.As(_member))).Items.Count);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("-name")]
    [InlineData("dailyFeeCents")]
    [InlineData("-dailyFeeCents")]
    [InlineData("createdAt")]
    [InlineData("-createdAt")]
    public async Task Each_sort_orders_by_its_key_then_id_ascending(string sort)
    {
        var (items, _) = await SearchAsync($"?sort={sort}&includeRetired=true");

        var descending = sort.StartsWith('-');
        Func<JsonElement, string> key = sort.TrimStart('-') switch
        {
            "name" => i => i.GetProperty("name").GetString()!.ToLowerInvariant(),
            "dailyFeeCents" => i => i.GetProperty("dailyFeeCents").GetInt64().ToString("D10"),
            _ => i => i.GetProperty("createdAt").GetString()!,
        };
        var expected = (descending
                ? items.OrderByDescending(key, StringComparer.Ordinal)
                : items.OrderBy(key, StringComparer.Ordinal))
            .ThenBy(Id, StringComparer.Ordinal)
            .Select(Id);
        Assert.Equal(expected, items.Select(Id));
        Assert.Equal(6, items.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("&sort=-name")]
    [InlineData("&sort=dailyFeeCents")]
    [InlineData("&sort=-dailyFeeCents")]
    [InlineData("&sort=createdAt")]
    [InlineData("&sort=-createdAt")]
    [InlineData("&sort=-dailyFeeCents&tag=a")]
    public async Task Walking_two_at_a_time_returns_every_match_once_in_order(string query)
    {
        var (all, _) = await SearchAsync("?includeRetired=true&limit=100" + query);
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var (items, next) = await SearchAsync("?includeRetired=true&limit=2" + query + (cursor is null ? "" : "&cursor=" + cursor));
            Assert.NotEmpty(items);
            seen.AddRange(items.Select(Id));
            cursor = next;
        } while (cursor is not null);

        Assert.Equal(all.Select(Id), seen);
    }

    [Fact]
    public async Task Name_cursors_stay_within_512_characters_for_the_longest_names()
    {
        var longest = string.Concat(Enumerable.Repeat("𝒜", 100));
        await AddAsync("long1", longest, "other", [], "good", 1, null);
        await AddAsync("long2", longest, "other", [], "good", 1, null);
        await AddAsync("long3", longest[2..] + "x", "other", [], "good", 1, null);
        var (all, _) = await SearchAsync("?category=other&limit=100");
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var (items, next) = await SearchAsync("?category=other&limit=1" + (cursor is null ? "" : "&cursor=" + cursor));
            seen.AddRange(items.Select(Id));
            Assert.True(next is null || next.Length <= 512, $"cursor of {next?.Length} chars");
            cursor = next;
        } while (cursor is not null);

        Assert.Equal(3, seen.Count);
        Assert.Equal(all.Select(Id), seen);
    }

    [Theory]
    [InlineData("?limit=1", "?limit=1&sort=name&includeRetired=false&q=")]
    [InlineData("?limit=1&maxDailyFeeCents=0100", "?limit=2&maxDailyFeeCents=100")]
    [InlineData("?limit=1&tag=a&tag=a", "?limit=1&tag=a")]
    [InlineData("?limit=1&condition=worn&condition=new", "?condition=new&condition=worn&condition=new")]
    [InlineData("?limit=1&availableFrom=2030-01-01&availableTo=2030-01-03", "?availableTo=2030-01-03&availableFrom=2030-01-01")]
    public async Task A_cursor_works_with_equivalent_filters(string issuedWith, string usedWith)
    {
        var (_, cursor) = await SearchAsync(issuedWith);
        Assert.NotNull(cursor);

        await SearchAsync(usedWith + "&cursor=" + cursor);
    }

    [Theory]
    [InlineData("?limit=1", "?limit=1&sort=-name")]
    [InlineData("?limit=1", "?limit=1&includeRetired=true")]
    [InlineData("?limit=1&maxDailyFeeCents=1000", "?limit=1&maxDailyFeeCents=1001")]
    [InlineData("?limit=1&tag=a", "?limit=1&tag=a&tag=b")]
    [InlineData("?limit=1&q=a", "?limit=1&q=A")]
    [InlineData("?limit=1&category=power-tools", "?limit=1")]
    [InlineData("?limit=1&condition=worn&condition=good", "?limit=1&condition=worn")]
    [InlineData("?limit=1&condition=worn&condition=good", "?limit=1")]
    [InlineData("?limit=1&availableFrom=2030-01-01&availableTo=2030-01-05", "?limit=1&availableFrom=2030-01-01&availableTo=2030-01-06")]
    [InlineData("?limit=1&availableFrom=2030-01-01&availableTo=2030-01-05", "?limit=1&availableFrom=2029-12-31&availableTo=2030-01-05")]
    [InlineData("?limit=1&availableFrom=2030-01-01&availableTo=2030-01-05", "?limit=1")]
    public async Task A_cursor_with_different_filters_is_invalid(string issuedWith, string usedWith)
    {
        var (_, cursor) = await SearchAsync(issuedWith);
        Assert.NotNull(cursor);

        var response = await app.Admin().GetAsync("/tools" + usedWith + "&cursor=" + cursor);

        await response.ShouldBeProblemAsync(400, "invalid-cursor");
    }

    [Theory]
    [InlineData("?q=a&q=b", "q")]
    [InlineData("?category=Garden", "category")]
    [InlineData("?category=garden&category=other", "category")]
    [InlineData("?category=", "category")]
    [InlineData("?tag=A", "tag")]
    [InlineData("?tag=a&tag=", "tag")]
    [InlineData("?condition=bad", "condition")]
    [InlineData("?maxDailyFeeCents=-1", "maxDailyFeeCents")]
    [InlineData("?maxDailyFeeCents=1.0", "maxDailyFeeCents")]
    [InlineData("?maxDailyFeeCents=9007199254740992", "maxDailyFeeCents")]
    [InlineData("?maxDailyFeeCents=1&maxDailyFeeCents=1", "maxDailyFeeCents")]
    [InlineData("?includeRetired=yes", "includeRetired")]
    [InlineData("?includeRetired=true&includeRetired=true", "includeRetired")]
    [InlineData("?sort=price", "sort")]
    [InlineData("?sort=", "sort")]
    [InlineData("?availableFrom=2030-01-01", "availableTo")]
    [InlineData("?availableTo=2030-01-01", "availableFrom")]
    [InlineData("?availableFrom=2030-01-01&availableTo=2030-01-01", "availableTo")]
    [InlineData("?availableFrom=2030-01-02&availableTo=2030-01-01", "availableTo")]
    [InlineData("?availableFrom=2030-02-30&availableTo=2030-01-01", "availableFrom")]
    [InlineData("?availableFrom=bad", "availableFrom,availableTo")]
    [InlineData("?availableFrom=&availableTo=2030-01-01", "availableFrom")]
    [InlineData("?category=x&sort=y&limit=0&tag=Z", "category,limit,sort,tag")]
    [InlineData("?limit=0&cursor=garbage", "limit")]
    public async Task Invalid_parameters_are_keyed_exactly(string query, string keys)
    {
        var response = await app.Admin().GetAsync("/tools" + query);

        await CreateMemberTests.AssertValidationKeysAsync(response, keys.Split(','));
    }

    [Fact]
    public async Task A_tampered_cursor_is_invalid()
    {
        var (_, cursor) = await SearchAsync("?limit=1");

        var response = await app.Admin().GetAsync("/tools?limit=1&cursor=" + cursor![..8] + cursor[9..]);

        await response.ShouldBeProblemAsync(400, "invalid-cursor");
    }
}
