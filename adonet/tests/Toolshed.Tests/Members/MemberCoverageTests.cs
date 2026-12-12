using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class MemberCoverageTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private async Task PayAsync(string memberId, long amount) =>
        await ApiClient.ExpectAsync(await Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, new { amountCents = amount }), 201);

    [Fact]
    public async Task ETAG1_member_etag_is_unchanged_by_a_balance_change()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync($"/members/{memberId}");

        await PayAsync(memberId, 250);

        Assert.Equal(etag, await Api.ETagOfAsync($"/members/{memberId}"));
    }

    [Fact]
    public async Task MEM_balanceCents_is_current_in_the_list_me_and_patch_responses()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        await PayAsync(memberId, 250);

        var listed = (await Api.GetJsonAsync("/members?limit=100")).GetProperty("items").EnumerateArray()
            .Single(m => ApiClient.Id(m) == memberId);
        var me = await Api.GetJsonAsync("/members/me", key);
        var patched = await ApiClient.JsonAsync(await Api.PatchAsync($"/members/{memberId}", key, new { displayName = "New" },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync("/members/me", key))));

        Assert.All(new[] { listed, me, patched }, m => Assert.Equal(-250, m.GetProperty("balanceCents").GetInt64()));
    }

    [Fact]
    public async Task ETAG1_role_change_changes_the_etag_and_the_new_one_gives_304()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync($"/members/{memberId}");

        var response = await Api.PatchAsync($"/members/{memberId}", ApiClient.AdminKey, new { role = "staff" }, headers: ApiClient.IfMatch(etag));
        var newETag = response.Headers.ETag!.ToString();

        Assert.NotEqual(etag, newETag);
        Assert.Equal(304, (int)(await Api.GetAsync($"/members/{memberId}", ApiClient.AdminKey,
            new Dictionary<string, string> { ["If-None-Match"] = newETag })).StatusCode);
    }

    [Fact]
    public async Task GEN8_suspended_comes_before_preconditions_and_preconditions_before_validation()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        await Problem.AssertAsync(await Api.PatchAsync($"/members/{memberId}", ApiClient.AdminKey, rawBody: """{"displayName": "  "}""",
            headers: ApiClient.IfMatch("\"stale\"")), 412, "precondition-failed");

        await Api.SuspendAsync(memberId);

        await Problem.AssertAsync(await Api.PatchAsync($"/members/{memberId}", key, new { displayName = "X" }), 403, "member-suspended");
        await Problem.AssertAsync(await Api.PatchAsync($"/members/{memberId}", key, new { displayName = "X" },
            headers: ApiClient.IfMatch("\"stale\"")), 403, "member-suspended");
    }

    [Fact]
    public async Task GEN8_staff_patching_another_member_without_if_match_is_403()
    {
        var (_, staffKey) = await Api.CreateMemberAsync("staff");
        var (otherId, _) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.PatchAsync($"/members/{otherId}", staffKey, new { displayName = "X" }), 403, "forbidden");
    }

    [Fact]
    public async Task MEM7_builtin_admin_validation_comes_before_protected_member_and_any_admin_gets_409()
    {
        var adminId = ApiClient.Id(await Api.GetJsonAsync("/members/me"));
        var etag = ApiClient.IfMatch(await Api.ETagOfAsync("/members/me"));
        var (_, otherAdminKey) = await Api.CreateMemberAsync("admin");

        await Problem.AssertValidationAsync(await Api.PatchAsync($"/members/{adminId}", ApiClient.AdminKey,
            rawBody: """{"role": "staff", "displayName": " "}""", headers: etag), "displayName");
        await Problem.AssertAsync(await Api.PatchAsync($"/members/{adminId}", otherAdminKey, new { status = "suspended" }, headers: etag),
            409, "protected-member");
    }

    [Fact]
    public async Task MEM7_empty_patch_is_200_and_keeps_the_etag()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var etag = await Api.ETagOfAsync("/members/me", key);

        var response = await Api.PatchAsync($"/members/{memberId}", key, rawBody: "{}", headers: ApiClient.IfMatch(etag));

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(etag, response.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task AUTH2_reset_restores_the_environment_key_after_rotation()
    {
        var adminId = ApiClient.Id(await Api.GetJsonAsync("/members/me"));
        var rotated = (await ApiClient.JsonAsync(await Api.PostAsync($"/members/{adminId}/api-key", ApiClient.AdminKey)))
            .GetProperty("apiKey").GetString()!;

        await Api.ResetAsync();

        Assert.Equal(200, (int)(await Api.GetAsync("/members/me", ApiClient.AdminKey)).StatusCode);
        Assert.Equal(401, (int)(await Api.GetAsync("/members/me", rotated)).StatusCode);
    }

    [Fact]
    public async Task MEM8_response_is_only_the_key_and_staff_can_rotate_their_own()
    {
        var (staffId, staffKey) = await Api.CreateMemberAsync("staff");

        var body = await ApiClient.JsonAsync(await ApiClient.ExpectAsync(
            await Api.PostAsync($"/members/{staffId}/api-key", staffKey, rawBody: "garbage"), 200));

        Assert.Equal(["apiKey"], body.EnumerateObject().Select(p => p.Name));
        await Problem.AssertAsync(await Api.PostAsync("/members/nobody/api-key", ApiClient.AdminKey), 404, "not-found");
    }

    [Theory]
    [InlineData("role=")]
    [InlineData("status=")]
    public async Task MEM6_empty_enum_filter_is_validation(string query) =>
        await Problem.AssertValidationAsync(await Api.GetAsync($"/members?{query}", ApiClient.AdminKey), query.TrimEnd('='));

    [Fact]
    public async Task MEM6_q_is_not_trimmed_and_combines_with_role()
    {
        var (staffId, _) = await Api.CreateMemberAsync("staff", displayName: "A Pat");
        await Api.CreateMemberAsync(displayName: "B Pat");
        await Api.CreateMemberAsync("staff", displayName: "Patrick");

        var found = (await Api.GetJsonAsync("/members?q=%20pat&role=staff")).GetProperty("items").EnumerateArray().Select(ApiClient.Id);

        Assert.Equal([staffId], found);
    }
}
