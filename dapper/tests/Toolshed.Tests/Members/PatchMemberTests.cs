using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class PatchMemberTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private async Task<string> BuiltInAdminIdAsync() =>
        (await (await app.Admin().GetAsync("/members/me")).ReadJsonAsync()).GetProperty("id").GetString()!;

    [Theory]
    [InlineData("application/merge-patch+json")]
    [InlineData("application/json")]
    [InlineData("application/merge-patch+json; charset=utf-8")]
    [InlineData("Application/Merge-Patch+JSON")]
    [InlineData("APPLICATION/JSON")]
    public async Task Admin_patches_display_name_role_and_status(string mediaType)
    {
        var member = await app.CreateMemberAsync();

        var response = await app.Admin().PatchJsonAsync($"/members/{member.Id}",
            """{"displayName":"  Robin  ","role":"staff","status":"suspended"}""", member.ETag, mediaType);

        Assert.Equal(200, (int)response.StatusCode);
        var body = await response.ReadJsonAsync();
        Assert.Equal("Robin", body.GetProperty("displayName").GetString());
        Assert.Equal("staff", body.GetProperty("role").GetString());
        Assert.Equal("suspended", body.GetProperty("status").GetString());
        Assert.Equal(member.Email, body.GetProperty("email").GetString());
        Assert.False(body.TryGetProperty("apiKey", out _));
        var etag = response.Headers.ETag!.Tag;
        Assert.NotEqual(member.ETag, etag);
        Assert.Equal(etag, await app.ETagOfAsync(member.Id));
    }

    [Fact]
    public async Task A_member_patches_their_own_display_name()
    {
        var member = await app.CreateMemberAsync();

        var response = await app.As(member).PatchJsonAsync($"/members/{member.Id}", """{"displayName":"Me"}""", member.ETag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("Me", (await response.ReadJsonAsync()).GetProperty("displayName").GetString());
    }

    /// <summary>MEM-3, MEM-7 (stage-1 v0.10, C-17): a patched <c>displayName</c> is stored trimmed, not only returned trimmed.</summary>
    [Fact]
    public async Task A_patched_display_name_is_stored_trimmed()
    {
        var member = await app.CreateMemberAsync();

        var response = await app.As(member).PatchJsonAsync(
            $"/members/{member.Id}", "{\"displayName\":\" \\t Robin \\u3000\\n\"}", member.ETag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("Robin", (await response.ReadJsonAsync()).GetProperty("displayName").GetString());
        var read = await app.Admin().GetAsync($"/members/{member.Id}");
        Assert.Equal("Robin", (await read.ReadJsonAsync()).GetProperty("displayName").GetString());
        Assert.Equal(response.Headers.ETag!.Tag, read.Headers.ETag!.Tag);
    }

    [Theory]
    [InlineData("member", """{"role":"member","status":"active","displayName":"Same"}""")]
    [InlineData("staff", """{"role":"staff"}""")]
    public async Task A_non_admin_may_send_their_current_role_and_status(string role, string json)
    {
        var member = await app.CreateMemberAsync(role);

        var response = await app.As(member).PatchJsonAsync($"/members/{member.Id}", json, member.ETag);

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("member", """{"role":"staff"}""")]
    [InlineData("member", """{"role":null}""")]
    [InlineData("member", """{"role":"bogus"}""")]
    [InlineData("member", """{"role":3}""")]
    [InlineData("member", """{"status":"suspended"}""")]
    [InlineData("member", """{"status":null,"displayName":""}""")]
    [InlineData("staff", """{"role":"admin"}""")]
    [InlineData("staff", """{"role":"member"}""")]
    public async Task A_non_admin_changing_role_or_status_is_forbidden_before_preconditions(string role, string json)
    {
        var member = await app.CreateMemberAsync(role);

        var response = await app.As(member).PatchJsonAsync($"/members/{member.Id}", json, ifMatch: null);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Staff_patching_another_member_is_forbidden()
    {
        var staff = await app.CreateMemberAsync("staff");
        var other = await app.CreateMemberAsync();

        var response = await app.As(staff).PatchJsonAsync($"/members/{other.Id}", """{"displayName":"X"}""", other.ETag);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task A_member_patching_another_member_gets_404()
    {
        var member = await app.CreateMemberAsync();
        var other = await app.CreateMemberAsync();

        var response = await app.As(member).PatchJsonAsync($"/members/{other.Id}", """{"displayName":"X"}""", other.ETag);

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task Unknown_member_is_404_before_preconditions()
    {
        var response = await app.Admin().PatchJsonAsync("/members/nope", "{}", ifMatch: null);

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task A_suspended_member_cannot_patch_themselves()
    {
        var member = await app.CreateMemberAsync();
        await app.SetStatusAsync(member.Id, "suspended");

        var response = await app.As(member).PatchJsonAsync(
            $"/members/{member.Id}", """{"displayName":"X"}""", await app.ETagOfAsync(member.Id));

        await response.ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task A_suspended_admin_cannot_create_members()
    {
        var admin = await app.CreateMemberAsync("admin");
        await app.SetStatusAsync(admin.Id, "suspended");

        var response = await app.As(admin).SendJsonAsync(HttpMethod.Post, "/members", """{"email":"a@b","displayName":"A"}""");

        await response.ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task A_suspended_member_can_still_read()
    {
        var member = await app.CreateMemberAsync();
        await app.SetStatusAsync(member.Id, "suspended");

        var response = await app.As(member).GetAsync("/members/me");

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Missing_or_empty_if_match_is_428_even_for_a_bad_body(string? ifMatch)
    {
        var member = await app.CreateMemberAsync();

        var response = await app.Admin().PatchJsonAsync($"/members/{member.Id}", "not json", ifMatch);

        await response.ShouldBeProblemAsync(428, "precondition-required");
    }

    [Theory]
    [InlineData("\"stale\"")]
    [InlineData("*")]
    [InlineData("W/{etag}")]
    [InlineData("{etag}, {etag}")]
    public async Task A_non_matching_if_match_is_412_even_for_an_invalid_body(string template)
    {
        var member = await app.CreateMemberAsync();

        var response = await app.Admin().PatchJsonAsync(
            $"/members/{member.Id}", """{"displayName":""}""", template.Replace("{etag}", member.ETag));

        await response.ShouldBeProblemAsync(412, "precondition-failed");
    }

    [Theory]
    [InlineData("""{"displayName":null,"role":null,"status":null}""", "displayName,role,status")]
    [InlineData("""{"displayName":"  "}""", "displayName")]
    [InlineData("""{"displayName":5}""", "displayName")]
    [InlineData("""{"role":"Staff","status":"gone"}""", "role,status")]
    [InlineData("""{"role":"","status":true}""", "role,status")]
    public async Task Invalid_values_are_keyed_exactly(string json, string keys)
    {
        var member = await app.CreateMemberAsync();

        var response = await app.Admin().PatchJsonAsync($"/members/{member.Id}", json, member.ETag);

        await CreateMemberTests.AssertValidationKeysAsync(response, keys.Split(','));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData("\"x\"")]
    public async Task A_body_that_is_not_an_object_is_a_validation_error(string json)
    {
        var member = await app.CreateMemberAsync();

        var response = await app.Admin().PatchJsonAsync($"/members/{member.Id}", json, member.ETag);

        await response.ShouldBeProblemAsync(400, "validation");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"displayName":"Test Member","role":"member","status":"active"}""")]
    [InlineData("""{"email":"new@example.com","id":"x","balanceCents":5,"createdAt":"2000-01-01T00:00:00Z","apiKey":"k"}""")]
    public async Task A_patch_that_changes_nothing_keeps_the_etag(string json)
    {
        var member = await app.CreateMemberAsync();

        var response = await app.Admin().PatchJsonAsync($"/members/{member.Id}", json, member.ETag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(member.ETag, response.Headers.ETag!.Tag);
        var body = await response.ReadJsonAsync();
        Assert.Equal(member.Email, body.GetProperty("email").GetString());
        Assert.Equal(member.Id, body.GetProperty("id").GetString());
        Assert.Equal(0, body.GetProperty("balanceCents").GetInt64());
    }

    [Theory]
    [InlineData("""{"role":"member"}""")]
    [InlineData("""{"status":"suspended"}""")]
    [InlineData("""{"role":"staff","displayName":"X"}""")]
    public async Task Changing_the_built_in_admins_role_or_status_is_protected(string json)
    {
        var id = await BuiltInAdminIdAsync();

        var response = await app.Admin().PatchJsonAsync($"/members/{id}", json, await app.ETagOfAsync(id));

        await response.ShouldBeProblemAsync(409, "protected-member");
    }

    [Fact]
    public async Task The_built_in_admin_may_keep_role_and_status_and_rename()
    {
        var id = await BuiltInAdminIdAsync();
        var etag = await app.ETagOfAsync(id);

        var renamed = await app.Admin().PatchJsonAsync(
            $"/members/{id}", """{"role":"admin","status":"active","displayName":"Boss"}""", etag);
        Assert.Equal(200, (int)renamed.StatusCode);
        var restored = await app.Admin().PatchJsonAsync(
            $"/members/{id}", """{"displayName":"Administrator"}""", renamed.Headers.ETag!.Tag);

        Assert.Equal(200, (int)restored.StatusCode);
        Assert.Equal(etag, restored.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task Another_admin_may_demote_an_admin_who_is_not_built_in()
    {
        var admin = await app.CreateMemberAsync("admin");

        var response = await app.Admin().PatchJsonAsync($"/members/{admin.Id}", """{"role":"member"}""", admin.ETag);

        Assert.Equal(200, (int)response.StatusCode);
    }
}
