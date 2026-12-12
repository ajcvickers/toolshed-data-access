using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

public class ToolPatchTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private async Task<(string Id, string ETag)> NewToolAsync(object? overrides = null)
    {
        var id = (await Api.CreateToolAsync(overrides)).GetProperty("id").GetString()!;
        return (id, await Api.ETagOfAsync($"/tools/{id}"));
    }

    private Task<HttpResponseMessage> PatchAsync(string id, string body, string? etag, string key = ApiClient.AdminKey) =>
        Api.PatchAsync($"/tools/{id}", key, rawBody: body, headers: etag is null ? null : ApiClient.IfMatch(etag));

    [Fact]
    public async Task TOOL3_get_returns_tool_with_etag_and_304()
    {
        var (id, etag) = await NewToolAsync();
        var (_, memberKey) = await Api.CreateMemberAsync();

        Assert.Equal(id, (await Api.GetJsonAsync($"/tools/{id}", memberKey)).GetProperty("id").GetString());
        var notModified = await Api.GetAsync($"/tools/{id}", memberKey, new Dictionary<string, string> { ["If-None-Match"] = etag });
        Assert.Equal(304, (int)notModified.StatusCode);
        await Problem.AssertAsync(await Api.GetAsync("/tools/missing", memberKey), 404, "not-found");
    }

    [Fact]
    public async Task TOOL4_patch_changes_only_present_properties()
    {
        var (id, etag) = await NewToolAsync(new { description = "keep", tags = new[] { "a" } });

        var response = await PatchAsync(id, """{"name": " New name ", "tags": ["z", "y"], "dailyFeeCents": 450.0}""", etag);

        var tool = await ApiClient.JsonAsync(await ApiClient.ExpectAsync(response, 200));
        Assert.Equal("New name", tool.GetProperty("name").GetString());
        Assert.Equal(["y", "z"], tool.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(450, tool.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal("keep", tool.GetProperty("description").GetString());
        Assert.NotEqual(etag, response.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task TOOL4_null_description_removes_it()
    {
        var (id, etag) = await NewToolAsync(new { description = "gone soon" });

        var tool = await ApiClient.JsonAsync(await PatchAsync(id, """{"description": null}""", etag));

        Assert.True(!tool.TryGetProperty("description", out var d) || d.ValueKind == JsonValueKind.Null);
    }

    [Theory]
    [InlineData("""{"name": null}""", "name")]
    [InlineData("""{"assetTag": null}""", "assetTag")]
    [InlineData("""{"category": null}""", "category")]
    [InlineData("""{"dailyFeeCents": null}""", "dailyFeeCents")]
    [InlineData("""{"depositCents": null}""", "depositCents")]
    [InlineData("""{"tags": null}""", "tags")]
    [InlineData("""{"condition": null}""", "condition")]
    [InlineData("""{"assetTag": "bad", "condition": "shiny"}""", "assetTag", "condition")]
    public async Task TOOL4_null_or_invalid_values_are_400(string body, params string[] keys)
    {
        var (id, etag) = await NewToolAsync();

        await Problem.AssertValidationAsync(await PatchAsync(id, body, etag), keys);
    }

    [Fact]
    public async Task TOOL4_read_only_and_unknown_properties_are_ignored_and_keep_etag()
    {
        var (id, etag) = await NewToolAsync();

        var response = await PatchAsync(id, """{"id": "x", "retired": true, "createdAt": "2000-01-01T00:00:00Z", "foo": 1}""", etag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.False((await ApiClient.JsonAsync(response)).GetProperty("retired").GetBoolean());
        Assert.Equal(etag, response.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task ETAG1_tool_etag_unchanged_by_noop_patch()
    {
        var (id, etag) = await NewToolAsync(new { name = "Same", tags = new[] { "b", "a" } });

        var response = await PatchAsync(id, """{"name": "Same", "tags": ["a", "b", "a"]}""", etag);

        Assert.Equal(etag, response.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task TOOL4_patch_to_duplicate_tag_is_409_case_insensitive()
    {
        await NewToolAsync(new { assetTag = "DUP-0001" });
        var (id, etag) = await NewToolAsync();

        await Problem.AssertAsync(await PatchAsync(id, """{"assetTag": "dup-0001"}""", etag), 409, "duplicate-asset-tag");
    }

    [Fact]
    public async Task TOOL4_retired_tool_can_be_patched_without_uniqueness_check()
    {
        await NewToolAsync(new { assetTag = "TAG-0001" });
        var (id, etag) = await NewToolAsync();
        await ApiClient.ExpectAsync(await Api.DeleteAsync($"/tools/{id}", ApiClient.AdminKey, ApiClient.IfMatch(etag)), 204);
        etag = await Api.ETagOfAsync($"/tools/{id}");

        var response = await PatchAsync(id, """{"assetTag": "tag-0001", "name": "Retired"}""", etag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("TAG-0001", (await ApiClient.JsonAsync(response)).GetProperty("assetTag").GetString());
    }

    [Fact]
    public async Task TOOL2_concurrent_create_and_patch_to_same_tag_one_wins()
    {
        var (id, etag) = await NewToolAsync();

        var patch = PatchAsync(id, """{"assetTag": "RAC-0001"}""", etag);
        var create = Api.PostAsync("/tools", ApiClient.AdminKey, ApiClient.ToolBody(new { assetTag = "rac-0001" }));
        var responses = await Task.WhenAll(patch, create);

        Assert.Single(responses, r => (int)r.StatusCode is 200 or 201);
        await Problem.AssertAsync(responses.Single(r => (int)r.StatusCode is not (200 or 201)), 409, "duplicate-asset-tag");
    }

    [Fact]
    public async Task TOOL4_member_gets_403_and_missing_tool_404_first()
    {
        var (id, etag) = await NewToolAsync();
        var (_, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await PatchAsync(id, """{"name": "x"}""", etag, key), 403, "forbidden");
        await Problem.AssertAsync(await PatchAsync("missing", """{"name": "x"}""", etag, key), 404, "not-found");
    }

    [Fact]
    public async Task TOOL4_suspended_staff_gets_member_suspended()
    {
        var (id, etag) = await NewToolAsync();
        var (staffId, key) = await Api.CreateMemberAsync("staff");
        await Api.SuspendAsync(staffId);

        await Problem.AssertAsync(await PatchAsync(id, """{"name": "x"}""", etag, key), 403, "member-suspended");
    }

    [Fact]
    public async Task TOOL4_needs_if_match()
    {
        var (id, _) = await NewToolAsync();

        await Problem.AssertAsync(await PatchAsync(id, """{"name": "x"}""", null), 428, "precondition-required");
        await Problem.AssertAsync(await PatchAsync(id, """{"name": "x"}""", "\"nope\""), 412, "precondition-failed");
    }

    [Fact]
    public async Task ETAG4_concurrent_tool_patches_one_wins()
    {
        var (id, etag) = await NewToolAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            PatchAsync(id, $$"""{"name": "Name {{i}}"}""", etag)));

        Assert.Single(responses, r => (int)r.StatusCode == 200);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 200))
            await Problem.AssertAsync(r, 412, "precondition-failed");
    }
}
