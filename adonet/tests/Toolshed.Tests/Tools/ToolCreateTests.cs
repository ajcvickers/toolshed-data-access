using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

public class ToolCreateTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private Task<HttpResponseMessage> CreateAsync(object? overrides = null, string key = ApiClient.AdminKey) =>
        Api.PostAsync("/tools", key, ApiClient.ToolBody(overrides));

    [Fact]
    public async Task TOOL1_create_returns_201_with_location_etag_and_full_shape()
    {
        var response = await CreateAsync(new { assetTag = "pwr-0042", name = "  Cordless drill 18V ", tags = new[] { "drill", "cordless", "drill" } });

        Assert.Equal(201, (int)response.StatusCode);
        var tool = await ApiClient.JsonAsync(response);
        var id = tool.GetProperty("id").GetString();
        Assert.Equal($"/tools/{id}", response.Headers.Location!.OriginalString);
        Assert.NotNull(response.Headers.ETag);
        Assert.Equal("PWR-0042", tool.GetProperty("assetTag").GetString());
        Assert.Equal("Cordless drill 18V", tool.GetProperty("name").GetString());
        Assert.True(!tool.TryGetProperty("description", out var d) || d.ValueKind == JsonValueKind.Null);
        Assert.Equal("power-tools", tool.GetProperty("category").GetString());
        Assert.Equal(["cordless", "drill"], tool.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("good", tool.GetProperty("condition").GetString());
        Assert.Equal(300, tool.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal(5000, tool.GetProperty("depositCents").GetInt64());
        Assert.False(tool.GetProperty("retired").GetBoolean());
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", tool.GetProperty("createdAt").GetString());
    }

    [Fact]
    public async Task TOOL1_read_only_properties_are_ignored()
    {
        var tool = await Api.CreateToolAsync(new { id = "mine", retired = true, createdAt = "2000-01-01T00:00:00Z" });

        Assert.NotEqual("mine", tool.GetProperty("id").GetString());
        Assert.False(tool.GetProperty("retired").GetBoolean());
        Assert.NotEqual("2000-01-01T00:00:00Z", tool.GetProperty("createdAt").GetString());
    }

    [Fact]
    public async Task TOOL1_defaults_for_null_optionals()
    {
        var tool = await Api.CreateToolAsync(new { tags = (string[]?)null, condition = (string?)null, description = (string?)null });

        Assert.Empty(tool.GetProperty("tags").EnumerateArray());
        Assert.Equal("good", tool.GetProperty("condition").GetString());
    }

    [Theory]
    [InlineData("member")]
    public async Task TOOL1_member_gets_403(string role)
    {
        var (_, key) = await Api.CreateMemberAsync(role);

        await Problem.AssertAsync(await CreateAsync(key: key), 403, "forbidden");
    }

    [Fact]
    public async Task TOOL1_staff_can_create_but_not_when_suspended()
    {
        var (id, key) = await Api.CreateMemberAsync("staff");
        Assert.Equal(201, (int)(await CreateAsync(key: key)).StatusCode);

        await Api.SuspendAsync(id);

        await Problem.AssertAsync(await CreateAsync(key: key), 403, "member-suspended");
    }

    [Theory]
    [InlineData("A-1234")]
    [InlineData("ABCDE-1234")]
    [InlineData("AB-123")]
    [InlineData("AB-1234567")]
    [InlineData("AB1234")]
    [InlineData("AB-1234\n")]
    [InlineData("ÄB-1234")]
    [InlineData("AB-１２３４")]
    public async Task TOOL2_invalid_asset_tag_is_keyed(string assetTag) =>
        await Problem.AssertValidationAsync(await CreateAsync(new { assetTag }), "assetTag");

    [Fact]
    public async Task TOOL2_duplicate_asset_tag_is_case_insensitive_409()
    {
        await Api.CreateToolAsync(new { assetTag = "HND-0001" });

        await Problem.AssertAsync(await CreateAsync(new { assetTag = "hnd-0001" }), 409, "duplicate-asset-tag");
    }

    [Fact]
    public async Task TOOL2_concurrent_creates_with_same_tag_one_wins()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 15).Select(i =>
            CreateAsync(new { assetTag = i % 2 == 0 ? "CON-1234" : "con-1234" })));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 201))
            await Problem.AssertAsync(r, 409, "duplicate-asset-tag");
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("")]
    public async Task TOOL2_blank_name_is_keyed(string name) =>
        await Problem.AssertValidationAsync(await CreateAsync(new { name }), "name");

    [Fact]
    public async Task TOOL2_name_length_counts_code_points()
    {
        Assert.Equal(201, (int)(await CreateAsync(new { name = string.Concat(Enumerable.Repeat("😀", 100)) })).StatusCode);
        await Problem.AssertValidationAsync(await CreateAsync(new { name = new string('n', 101) }), "name");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  spaced  ")]
    [InlineData("line\nbreak")]
    public async Task TOOL2_description_is_kept_verbatim(string description)
    {
        var tool = await Api.CreateToolAsync(new { description });

        Assert.Equal(description, tool.GetProperty("description").GetString());
    }

    [Fact]
    public async Task TOOL2_description_at_most_2000_code_points()
    {
        Assert.Equal(201, (int)(await CreateAsync(new { description = string.Concat(Enumerable.Repeat("😀", 2000)) })).StatusCode);
        await Problem.AssertValidationAsync(await CreateAsync(new { description = new string('d', 2001) }), "description");
    }

    [Fact]
    public async Task TOOL2_tags_are_deduplicated_and_sorted_ordinally()
    {
        var tool = await Api.CreateToolAsync(new { tags = new[] { "b", "a-1", "b", "a", "9" } });

        Assert.Equal(["9", "a", "a-1", "b"], tool.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
    }

    [Fact]
    public async Task TOOL2_ten_distinct_tags_after_dedup_is_ok()
    {
        var tags = Enumerable.Range(0, 10).Select(i => $"t{i}").Append("t0").ToArray();

        Assert.Equal(201, (int)(await CreateAsync(new { tags })).StatusCode);
    }

    public static TheoryData<string> InvalidTags() => new()
    {
        """["A"]""",
        """["x y"]""",
        """[""]""",
        $"[\"{new string('a', 31)}\"]",
        """[1]""",
        """[null]""",
        """["ok", "a\n"]""",
        "\"tag\"",
        """{"a": 1}""",
        "[" + string.Join(",", Enumerable.Range(0, 11).Select(i => $"\"t{i}\"")) + "]",
    };

    [Theory]
    [MemberData(nameof(InvalidTags))]
    public async Task TOOL2_any_tag_problem_is_keyed_tags(string tagsJson)
    {
        var body = JsonSerializer.Serialize(ApiClient.ToolBody()).TrimEnd('}') + $", \"tags\": {tagsJson}}}";

        await Problem.AssertValidationAsync(await Api.PostAsync("/tools", ApiClient.AdminKey, rawBody: body), "tags");
    }

    [Theory]
    [InlineData("category", "Garden")]
    [InlineData("category", "tools")]
    [InlineData("condition", "GOOD")]
    [InlineData("condition", "excellent")]
    public async Task TOOL2_enums_are_case_sensitive(string property, string value) =>
        await Problem.AssertValidationAsync(
            await CreateAsync(new Dictionary<string, object> { [property] = value }), property);

    [Theory]
    [InlineData("dailyFeeCents", -1)]
    [InlineData("dailyFeeCents", 100001)]
    [InlineData("depositCents", -1)]
    [InlineData("depositCents", 1000001)]
    public async Task TOOL2_fee_out_of_range_is_keyed(string property, long value) =>
        await Problem.AssertValidationAsync(
            await CreateAsync(new Dictionary<string, object> { [property] = value }), property);

    [Fact]
    public async Task TOOL2_fee_bounds_are_inclusive()
    {
        var tool = await Api.CreateToolAsync(new { dailyFeeCents = 100000, depositCents = 1000000 });
        await Api.CreateToolAsync(new { dailyFeeCents = 0, depositCents = 0 });

        Assert.Equal(100000, tool.GetProperty("dailyFeeCents").GetInt64());
    }

    [Fact]
    public async Task GEN7_every_missing_required_property_is_keyed() =>
        await Problem.AssertValidationAsync(await Api.PostAsync("/tools", ApiClient.AdminKey, rawBody: "{}"),
            "assetTag", "name", "category", "dailyFeeCents", "depositCents");

    [Fact]
    public async Task TOOL2_retired_tools_asset_tag_can_be_reused()
    {
        var tool = await Api.CreateToolAsync(new { assetTag = "OLD-0001" });
        var id = tool.GetProperty("id").GetString();
        var etag = await Api.ETagOfAsync($"/tools/{id}");
        await ApiClient.ExpectAsync(await Api.DeleteAsync($"/tools/{id}", ApiClient.AdminKey, ApiClient.IfMatch(etag)), 204);

        Assert.Equal(201, (int)(await CreateAsync(new { assetTag = "old-0001" })).StatusCode);
    }
}
