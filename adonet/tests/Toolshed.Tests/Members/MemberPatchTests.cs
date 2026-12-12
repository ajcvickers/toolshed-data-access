using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class MemberPatchTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private Task<HttpResponseMessage> PatchAsync(string id, string key, object body, string? etag) =>
        Api.PatchAsync($"/members/{id}", key, body, headers: etag is null ? null : ApiClient.IfMatch(etag));

    [Theory]
    [InlineData("Application/Merge-Patch+JSON")]
    [InlineData("APPLICATION/JSON")]
    public async Task GEN1_patch_media_type_letter_case_does_not_matter(string contentType)
    {
        // v0.10 C-15.
        var (id, key) = await Api.CreateMemberAsync();

        var response = await Api.SendAsync(HttpMethod.Patch, $"/members/{id}", key, json: new { displayName = "Robin" },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync("/members/me", key)), contentType: contentType);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("Robin", (await ApiClient.JsonAsync(response)).GetProperty("displayName").GetString());
    }

    private async Task<string> AdminIdAsync() =>
        (await Api.GetJsonAsync("/members/me")).GetProperty("id").GetString()!;

    [Fact]
    public async Task MEM7_member_patches_own_displayName_and_gets_new_etag()
    {
        var (id, key) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync("/members/me", key);

        var response = await PatchAsync(id, key, new { displayName = "  Robin " }, etag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("Robin", (await ApiClient.JsonAsync(response)).GetProperty("displayName").GetString());
        Assert.Equal("Robin", (await Api.GetJsonAsync("/members/me", key)).GetProperty("displayName").GetString());
        Assert.NotEqual(etag, response.Headers.ETag!.ToString());
        Assert.Equal(response.Headers.ETag!.ToString(), await Api.ETagOfAsync("/members/me", key));
    }

    [Fact]
    public async Task GEN1_patch_accepts_plain_application_json()
    {
        var (id, key) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync("/members/me", key);

        var response = await Api.SendAsync(HttpMethod.Patch, $"/members/{id}", key,
            json: new { displayName = "Robin" }, headers: ApiClient.IfMatch(etag));

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task ETAG1_patch_that_changes_nothing_keeps_etag()
    {
        var (id, key) = await Api.CreateMemberAsync(displayName: "Pat");
        var etag = await Api.ETagOfAsync("/members/me", key);

        var response = await PatchAsync(id, key, new { displayName = "Pat", email = "ignored@x.com", balanceCents = 5 }, etag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(etag, response.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task MEM7_missing_or_blank_if_match_is_428()
    {
        var (id, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await PatchAsync(id, key, new { displayName = "X" }, null), 428, "precondition-required");
        await Problem.AssertAsync(await PatchAsync(id, key, new { displayName = "X" }, "  "), 428, "precondition-required");
    }

    [Theory]
    [InlineData("\"999\"")]
    [InlineData("*")]
    [InlineData("W/{0}")]
    [InlineData("{0}, \"999\"")]
    public async Task ETAG2_non_matching_if_match_is_412(string template)
    {
        var (id, key) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync("/members/me", key);

        var response = await PatchAsync(id, key, new { displayName = "X" }, string.Format(template, etag));

        await Problem.AssertAsync(response, 412, "precondition-failed");
    }

    [Fact]
    public async Task ETAG2_if_match_with_surrounding_whitespace_matches()
    {
        var (id, key) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync("/members/me", key);

        Assert.Equal(200, (int)(await PatchAsync(id, key, new { displayName = "X" }, $"  {etag} ")).StatusCode);
    }

    [Fact]
    public async Task MEM7_member_sending_current_role_is_allowed()
    {
        var (id, key) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync("/members/me", key);

        var response = await PatchAsync(id, key, new { role = "member", status = "active" }, etag);

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("""{"role": "admin"}""")]
    [InlineData("""{"role": "bogus"}""")]
    [InlineData("""{"status": null}""")]
    [InlineData("""{"status": 5}""")]
    [InlineData("""{"status": "suspended"}""")]
    public async Task MEM7_non_admin_changing_role_or_status_is_403(string body)
    {
        var (id, key) = await Api.CreateMemberAsync("staff");

        // No If-Match: 403 (step 4) comes before 428 (step 6).
        var response = await Api.PatchAsync($"/members/{id}", key, rawBody: body);

        await Problem.AssertAsync(response, 403, "forbidden");
    }

    [Fact]
    public async Task MEM7_staff_patching_someone_else_is_403()
    {
        var (_, staffKey) = await Api.CreateMemberAsync("staff");
        var (otherId, _) = await Api.CreateMemberAsync();

        var response = await PatchAsync(otherId, staffKey, new { displayName = "X" }, "\"1\"");

        await Problem.AssertAsync(response, 403, "forbidden");
    }

    [Fact]
    public async Task AUTH5_member_patching_someone_else_is_404()
    {
        var (_, key) = await Api.CreateMemberAsync();
        var (otherId, _) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await PatchAsync(otherId, key, new { displayName = "X" }, "\"1\""), 404, "not-found");
    }

    [Fact]
    public async Task MEM7_admin_patches_role_and_status_of_others()
    {
        var (id, key) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync($"/members/{id}");

        var response = await PatchAsync(id, ApiClient.AdminKey, new { role = "staff", status = "suspended", displayName = "S" }, etag);

        var body = await ApiClient.JsonAsync(await ApiClient.ExpectAsync(response, 200));
        Assert.Equal("staff", body.GetProperty("role").GetString());
        Assert.Equal("suspended", body.GetProperty("status").GetString());
        Assert.Equal("staff", (await Api.GetJsonAsync("/members/me", key)).GetProperty("role").GetString());
    }

    [Theory]
    [InlineData("""{"displayName": null}""", "displayName")]
    [InlineData("""{"displayName": "   "}""", "displayName")]
    [InlineData("""{"role": null, "status": "frozen"}""", "role", "status")]
    public async Task MEM7_invalid_values_are_400(string body, params string[] keys)
    {
        var (id, _) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync($"/members/{id}");

        var response = await Api.PatchAsync($"/members/{id}", ApiClient.AdminKey, rawBody: body, headers: ApiClient.IfMatch(etag));

        await Problem.AssertValidationAsync(response, keys);
    }

    [Fact]
    public async Task MEM7_changing_builtin_admin_role_or_status_is_409_protected_member()
    {
        var adminId = await AdminIdAsync();
        var etag = await Api.ETagOfAsync("/members/me");

        await Problem.AssertAsync(await PatchAsync(adminId, ApiClient.AdminKey, new { role = "staff" }, etag), 409, "protected-member");
        await Problem.AssertAsync(await PatchAsync(adminId, ApiClient.AdminKey, new { status = "suspended" }, etag), 409, "protected-member");
        Assert.Equal(200, (int)(await PatchAsync(adminId, ApiClient.AdminKey, new { role = "admin", displayName = "Boss" }, etag)).StatusCode);
    }

    [Fact]
    public async Task AUTH4_suspended_member_patching_self_is_403_member_suspended()
    {
        var (id, key) = await Api.CreateMemberAsync();
        await Api.SuspendAsync(id);
        var etag = await Api.ETagOfAsync("/members/me", key);

        await Problem.AssertAsync(await PatchAsync(id, key, new { displayName = "X" }, etag), 403, "member-suspended");
    }

    [Fact]
    public async Task GEN8_precondition_comes_before_validation()
    {
        var (id, key) = await Api.CreateMemberAsync();

        var response = await Api.PatchAsync($"/members/{id}", key, rawBody: "not json");

        await Problem.AssertAsync(response, 428, "precondition-required");
    }

    [Fact]
    public async Task GEN8_missing_member_is_404_before_anything_else()
    {
        var (_, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.PatchAsync("/members/nope", key, rawBody: "x"), 404, "not-found");
        await Problem.AssertAsync(await Api.PatchAsync("/members/nope", ApiClient.AdminKey, rawBody: "x"), 404, "not-found");
    }

    [Fact]
    public async Task ETAG4_concurrent_patches_with_same_if_match_one_wins()
    {
        var (id, _) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync($"/members/{id}");

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            PatchAsync(id, ApiClient.AdminKey, new { displayName = $"Name {i}" }, etag)));

        Assert.Single(responses, r => (int)r.StatusCode == 200);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 200))
            await Problem.AssertAsync(r, 412, "precondition-failed");
    }
}
