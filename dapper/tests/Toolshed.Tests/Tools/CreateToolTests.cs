using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Tools;

public class CreateToolTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private static string Body(string extra = "", string? assetTag = null) =>
        $$"""{"assetTag":"{{assetTag ?? TestTools.NewAssetTag()}}","name":"Drill","category":"power-tools","dailyFeeCents":300,"depositCents":5000{{extra}}}""";

    private Task<HttpResponseMessage> CreateAsync(string json, HttpClient? client = null) =>
        (client ?? app.Admin()).SendJsonAsync(HttpMethod.Post, "/tools", json);

    [Fact]
    public async Task Staff_create_a_tool_with_location_and_etag()
    {
        var staff = await app.CreateMemberAsync("staff");
        var tag = "pwr-" + Random.Shared.Next(1000, 9999);

        var response = await app.As(staff).PostAsJsonAsync("/tools", new
        {
            assetTag = tag,
            name = "  Cordless drill 18V  ",
            description = "  Comes with two batteries.  ",
            category = "power-tools",
            tags = new[] { "drill", "cordless", "drill" },
            condition = "worn",
            dailyFeeCents = 300,
            depositCents = 5000,
        });

        Assert.Equal(201, (int)response.StatusCode);
        var tool = await response.ReadJsonAsync();
        var id = tool.GetProperty("id").GetString()!;
        Assert.Equal($"/tools/{id}", response.Headers.Location?.OriginalString);
        Assert.Matches("^\"[^\"]*\"$", response.Headers.ETag!.Tag);
        Assert.Equal(tag.ToUpperInvariant(), tool.GetProperty("assetTag").GetString());
        Assert.Equal("Cordless drill 18V", tool.GetProperty("name").GetString());
        Assert.Equal("  Comes with two batteries.  ", tool.GetProperty("description").GetString());
        Assert.Equal("power-tools", tool.GetProperty("category").GetString());
        Assert.Equal(["cordless", "drill"], tool.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("worn", tool.GetProperty("condition").GetString());
        Assert.Equal(300, tool.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal(5000, tool.GetProperty("depositCents").GetInt64());
        Assert.False(tool.GetProperty("retired").GetBoolean());
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", tool.GetProperty("createdAt").GetString());
    }

    [Fact]
    public async Task Optional_properties_take_their_defaults()
    {
        var response = await CreateAsync(Body(""","description":null,"tags":null,"condition":null"""));

        Assert.Equal(201, (int)response.StatusCode);
        var tool = await response.ReadJsonAsync();
        Assert.True(!tool.TryGetProperty("description", out var d) || d.ValueKind == JsonValueKind.Null);
        Assert.Empty(tool.GetProperty("tags").EnumerateArray());
        Assert.Equal("good", tool.GetProperty("condition").GetString());
    }

    [Fact]
    public async Task An_empty_description_is_kept()
    {
        var response = await CreateAsync(Body(""","description":"" """));

        Assert.Equal("", (await response.ReadJsonAsync()).GetProperty("description").GetString());
    }

    [Fact]
    public async Task Read_only_properties_are_ignored_and_integral_numbers_accepted()
    {
        var response = await CreateAsync(
            $$"""{"assetTag":"{{TestTools.NewAssetTag()}}","name":"Drill","category":"garden","dailyFeeCents":300.0,"depositCents":0,"id":"mine","retired":true,"createdAt":"2000-01-01T00:00:00Z"}""");

        Assert.Equal(201, (int)response.StatusCode);
        var tool = await response.ReadJsonAsync();
        Assert.NotEqual("mine", tool.GetProperty("id").GetString());
        Assert.False(tool.GetProperty("retired").GetBoolean());
        Assert.DoesNotContain("2000", tool.GetProperty("createdAt").GetString());
        Assert.Equal(300, tool.GetProperty("dailyFeeCents").GetInt64());
    }

    [Fact]
    public async Task Ten_tags_after_deduplication_are_accepted()
    {
        var tags = string.Join(",", Enumerable.Range(0, 10).Select(i => $"\"t{i}\"")) + ",\"t0\"";

        var response = await CreateAsync(Body($$""","tags":[{{tags}}]"""));

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(10, (await response.ReadJsonAsync()).GetProperty("tags").GetArrayLength());
    }

    [Fact]
    public async Task Limits_are_inclusive()
    {
        var response = await CreateAsync(
            $$"""{"assetTag":"abcd-123456","name":"{{new string('n', 100)}}","description":"{{new string('d', 2000)}}","category":"other","tags":["{{new string('t', 30)}}"],"dailyFeeCents":100000,"depositCents":1000000}""");

        Assert.Equal(201, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("{}", "assetTag,category,dailyFeeCents,depositCents,name")]
    [InlineData("""{"assetTag":null,"name":null,"category":null,"dailyFeeCents":null,"depositCents":null}""", "assetTag,category,dailyFeeCents,depositCents,name")]
    public async Task Required_properties_are_keyed(string json, string keys)
    {
        await CreateMemberTests.AssertValidationKeysAsync(await CreateAsync(json), keys.Split(','));
    }

    [Theory]
    [InlineData("assetTag", "\"A-1234\"")]
    [InlineData("assetTag", "\"ABCDE-1234\"")]
    [InlineData("assetTag", "\"AB-123\"")]
    [InlineData("assetTag", "\"AB-1234567\"")]
    [InlineData("assetTag", "\"AB_1234\"")]
    [InlineData("assetTag", "\"AB-1234\\n\"")]
    [InlineData("assetTag", "\"ÄB-1234\"")]
    [InlineData("assetTag", "5")]
    [InlineData("name", "\" \"")]
    [InlineData("name", "\"\"")]
    [InlineData("name", "[]")]
    [InlineData("description", "5")]
    [InlineData("category", "\"Garden\"")]
    [InlineData("category", "\"tools\"")]
    [InlineData("tags", "\"a\"")]
    [InlineData("tags", "[1]")]
    [InlineData("tags", "[\"A\"]")]
    [InlineData("tags", "[\"\"]")]
    [InlineData("tags", "[\"a b\"]")]
    [InlineData("tags", "[null]")]
    [InlineData("condition", "\"bad\"")]
    [InlineData("condition", "\"Good\"")]
    [InlineData("dailyFeeCents", "-1")]
    [InlineData("dailyFeeCents", "100001")]
    [InlineData("dailyFeeCents", "1.5")]
    [InlineData("dailyFeeCents", "\"3\"")]
    [InlineData("dailyFeeCents", "1e300")]
    [InlineData("depositCents", "1000001")]
    [InlineData("depositCents", "-0.5")]
    public async Task Invalid_values_are_keyed_by_property(string property, string value)
    {
        // A later duplicate property would be untested (GEN-2), so replace the original instead.
        var document = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Body())!;
        document[property] = JsonDocument.Parse(value).RootElement;

        var response = await CreateAsync(JsonSerializer.Serialize(document));

        await CreateMemberTests.AssertValidationKeysAsync(response, [property]);
    }

    [Fact]
    public async Task Overlong_values_are_keyed()
    {
        var tags = string.Join(",", Enumerable.Range(0, 11).Select(i => $"\"t{i}\""));
        var json = $$"""{"assetTag":"AB-1234","name":"{{new string('n', 101)}}","description":"{{new string('d', 2001)}}","category":"other","tags":[{{tags}}],"dailyFeeCents":1,"depositCents":1}""";

        await CreateMemberTests.AssertValidationKeysAsync(await CreateAsync(json), ["description", "name", "tags"]);
    }

    [Fact]
    public async Task A_31_character_tag_is_invalid()
    {
        await CreateMemberTests.AssertValidationKeysAsync(
            await CreateAsync(Body($$""","tags":["{{new string('t', 31)}}"]""")), ["tags"]);
    }

    [Fact]
    public async Task Asset_tags_are_unique_case_insensitively()
    {
        var tool = await app.CreateToolAsync();

        var response = await CreateAsync(Body(assetTag: tool.AssetTag.ToLowerInvariant()));

        await response.ShouldBeProblemAsync(409, "duplicate-asset-tag");
    }

    [Fact]
    public async Task Members_are_forbidden_even_with_an_invalid_body()
    {
        var member = await app.CreateMemberAsync();

        await (await CreateAsync("{}", app.As(member))).ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Suspended_staff_are_stopped_before_validation()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(staff.Id, "suspended");

        await (await CreateAsync("{}", app.As(staff))).ShouldBeProblemAsync(403, "member-suspended");
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    public async Task A_body_that_is_not_an_object_is_a_validation_error(string json)
    {
        await (await CreateAsync(json)).ShouldBeProblemAsync(400, "validation");
    }
}
