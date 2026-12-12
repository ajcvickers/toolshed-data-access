using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class MemberCreateTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task MEM1_admin_creates_member_201_with_apiKey_location_etag()
    {
        var response = await Api.PostAsync("/members", ApiClient.AdminKey,
            new { email = "Pat@Example.com", displayName = "Pat" });

        Assert.Equal(201, (int)response.StatusCode);
        var body = await ApiClient.JsonAsync(response);
        var id = body.GetProperty("id").GetString();
        Assert.Equal($"/members/{id}", response.Headers.Location!.OriginalString);
        Assert.NotNull(response.Headers.ETag);
        Assert.Equal("Pat@Example.com", body.GetProperty("email").GetString());
        Assert.Equal("Pat", body.GetProperty("displayName").GetString());
        Assert.Equal("member", body.GetProperty("role").GetString());
        Assert.Equal("active", body.GetProperty("status").GetString());
        Assert.Equal(0, body.GetProperty("balanceCents").GetInt64());
        Assert.True(body.TryGetProperty("createdAt", out _));
        var key = body.GetProperty("apiKey").GetString()!;
        Assert.InRange(key.Length, 16, 128);
        Assert.Matches("^[A-Za-z0-9._~-]+$", key);

        var me = await Api.GetJsonAsync("/members/me", key);
        Assert.Equal(id, me.GetProperty("id").GetString());
        Assert.False(me.TryGetProperty("apiKey", out _));
    }

    [Fact]
    public async Task MEM1_role_null_defaults_to_member_and_status_is_ignored()
    {
        var response = await Api.PostAsync("/members", ApiClient.AdminKey,
            new { email = ApiClient.UniqueEmail(), displayName = "Pat", role = (string?)null, status = "suspended" });

        var body = await ApiClient.JsonAsync(await ApiClient.ExpectAsync(response, 201));
        Assert.Equal("member", body.GetProperty("role").GetString());
        Assert.Equal("active", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task MEM1_admin_can_create_staff_and_admin()
    {
        var (_, staffKey) = await Api.CreateMemberAsync("staff");
        var (_, adminKey) = await Api.CreateMemberAsync("admin");

        Assert.Equal("staff", (await Api.GetJsonAsync("/members/me", staffKey)).GetProperty("role").GetString());
        Assert.Equal("admin", (await Api.GetJsonAsync("/members/me", adminKey)).GetProperty("role").GetString());
    }

    [Theory]
    [InlineData("staff")]
    [InlineData("member")]
    public async Task MEM1_non_admin_gets_403(string role)
    {
        var (_, key) = await Api.CreateMemberAsync(role);

        var response = await Api.PostAsync("/members", key, new { email = ApiClient.UniqueEmail(), displayName = "X" });

        await Problem.AssertAsync(response, 403, "forbidden");
    }

    [Fact]
    public async Task GEN8_forbidden_comes_before_validation()
    {
        var (_, key) = await Api.CreateMemberAsync("staff");

        var response = await Api.PostAsync("/members", key, rawBody: "not json");

        await Problem.AssertAsync(response, 403, "forbidden");
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("@b")]
    [InlineData("a@")]
    [InlineData("a@b@c")]
    public async Task MEM2_invalid_email_is_keyed_email(string email)
    {
        var response = await Api.PostAsync("/members", ApiClient.AdminKey, new { email, displayName = "Pat" });

        await Problem.AssertValidationAsync(response, "email");
    }

    [Theory]
    [InlineData("x@b")]
    [InlineData("x@localhost")]
    [InlineData("a..b@example.com")]
    [InlineData("x y@example.com")]
    [InlineData(" x@example.com ")]
    [InlineData("ünïcødé@bücher.example")]
    [InlineData("用户@例子.广告")]
    public async Task MEM2_any_email_meeting_the_listed_rules_is_accepted_and_stored_as_given(string email)
    {
        // v0.10 C-19: the listed rules are the whole of the email validation.
        var response = await Api.PostAsync("/members", ApiClient.AdminKey, new { email, displayName = "Pat" });

        var created = await ApiClient.JsonAsync(await ApiClient.ExpectAsync(response, 201));
        Assert.Equal(email, created.GetProperty("email").GetString());
        Assert.Equal(email, (await Api.GetJsonAsync($"/members/{ApiClient.Id(created)}")).GetProperty("email").GetString());
    }

    [Theory]
    [InlineData("Application/JSON")]
    [InlineData("APPLICATION/JSON; Charset=UTF-8")]
    public async Task GEN1_media_type_letter_case_does_not_matter(string contentType)
    {
        // v0.10 C-15.
        var response = await Api.SendAsync(HttpMethod.Post, "/members", ApiClient.AdminKey,
            json: new { email = ApiClient.UniqueEmail(), displayName = "P" }, contentType: contentType);

        Assert.Equal(201, (int)response.StatusCode);
    }

    [Fact]
    public async Task MEM2_email_length_counts_supplementary_characters_as_one_code_point()
    {
        // 254 code points but 506 UTF-16 units.
        var ok = string.Concat(Enumerable.Repeat("😀", 252)) + "@b";

        await ApiClient.ExpectAsync(await Api.PostAsync("/members", ApiClient.AdminKey, new { email = ok, displayName = "P" }), 201);
        await Problem.AssertValidationAsync(
            await Api.PostAsync("/members", ApiClient.AdminKey, new { email = "😀" + ok, displayName = "P" }), "email");
    }

    [Fact]
    public async Task MEM2_email_length_is_at_most_254_code_points()
    {
        var ok = new string('é', 254 - "@x.io".Length) + "@x.io";
        var tooLong = "é" + ok;

        await ApiClient.ExpectAsync(await Api.PostAsync("/members", ApiClient.AdminKey, new { email = ok, displayName = "P" }), 201);
        await Problem.AssertValidationAsync(
            await Api.PostAsync("/members", ApiClient.AdminKey, new { email = tooLong, displayName = "P" }), "email");
    }

    [Theory]
    [InlineData("Pat@X.com", "pat@x.COM")]
    [InlineData("Émile@x.com", "émile@X.com")]
    public async Task MEM2_duplicate_email_is_case_insensitive(string first, string second)
    {
        await Api.CreateMemberAsync(email: first);

        var response = await Api.PostAsync("/members", ApiClient.AdminKey, new { email = second, displayName = "P" });

        await Problem.AssertAsync(response, 409, "duplicate-email");
    }

    [Fact]
    public async Task MEM2_duplicate_of_builtin_admin_email_is_409()
    {
        var response = await Api.PostAsync("/members", ApiClient.AdminKey,
            new { email = "ADMIN@toolshed.local", displayName = "P" });

        await Problem.AssertAsync(response, 409, "duplicate-email");
    }

    [Fact]
    public async Task MEM3_displayName_is_trimmed()
    {
        var response = await Api.PostAsync("/members", ApiClient.AdminKey,
            new { email = ApiClient.UniqueEmail(), displayName = "  Pat 　" });

        Assert.Equal("Pat", (await ApiClient.JsonAsync(response)).GetProperty("displayName").GetString());
    }

    [Theory]
    [InlineData(" \t ")]
    [InlineData("")]
    public async Task MEM3_blank_displayName_is_keyed(string displayName)
    {
        var response = await Api.PostAsync("/members", ApiClient.AdminKey,
            new { email = ApiClient.UniqueEmail(), displayName });

        await Problem.AssertValidationAsync(response, "displayName");
    }

    [Fact]
    public async Task MEM3_displayName_length_counts_code_points_after_trim()
    {
        var ok = " " + string.Concat(Enumerable.Repeat("😀", 100)) + " ";
        var tooLong = new string('a', 101);

        await ApiClient.ExpectAsync(await Api.PostAsync("/members", ApiClient.AdminKey,
            new { email = ApiClient.UniqueEmail(), displayName = ok }), 201);
        await Problem.AssertValidationAsync(await Api.PostAsync("/members", ApiClient.AdminKey,
            new { email = ApiClient.UniqueEmail(), displayName = tooLong }), "displayName");
    }

    [Fact]
    public async Task GEN7_all_invalid_inputs_are_reported()
    {
        var response = await Api.PostAsync("/members", ApiClient.AdminKey,
            rawBody: """{"email": 5, "displayName": null, "role": "Admin"}""");

        await Problem.AssertValidationAsync(response, "email", "displayName", "role");
    }

    [Fact]
    public async Task GEN7_missing_required_properties_are_keyed()
    {
        var response = await Api.PostAsync("/members", ApiClient.AdminKey, rawBody: "{}");

        await Problem.AssertValidationAsync(response, "email", "displayName");
    }

    [Fact]
    public async Task MEM1_concurrent_duplicate_email_exactly_one_succeeds()
    {
        var email = ApiClient.UniqueEmail();

        var responses = await Task.WhenAll(Enumerable.Range(0, 15).Select(i =>
            Api.PostAsync("/members", ApiClient.AdminKey, new { email = i % 2 == 0 ? email : email.ToUpperInvariant(), displayName = "P" })));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 201))
            await Problem.AssertAsync(r, 409, "duplicate-email");
    }

    [Fact]
    public async Task AUTH4_suspended_admin_cannot_create()
    {
        var (id, key) = await Api.CreateMemberAsync("admin");
        await Api.SuspendAsync(id);

        var response = await Api.PostAsync("/members", key, new { email = ApiClient.UniqueEmail(), displayName = "P" });

        await Problem.AssertAsync(response, 403, "member-suspended");
    }

    [Fact]
    public async Task MEM5_staff_reads_anyone_member_reads_only_self()
    {
        var (staffId, staffKey) = await Api.CreateMemberAsync("staff");
        var (memberId, memberKey) = await Api.CreateMemberAsync();

        Assert.Equal(200, (int)(await Api.GetAsync($"/members/{memberId}", staffKey)).StatusCode);
        Assert.Equal(200, (int)(await Api.GetAsync($"/members/{memberId}", memberKey)).StatusCode);
        await Problem.AssertAsync(await Api.GetAsync($"/members/{staffId}", memberKey), 404, "not-found");
    }

    [Fact]
    public async Task AUTH4_suspended_member_can_still_read()
    {
        var (id, key) = await Api.CreateMemberAsync();
        await Api.SuspendAsync(id);

        var me = await Api.GetJsonAsync("/members/me", key);

        Assert.Equal("suspended", me.GetProperty("status").GetString());
    }

    [Fact]
    public async Task GEN1_charset_parameter_is_accepted()
    {
        var response = await Api.SendAsync(HttpMethod.Post, "/members", ApiClient.AdminKey,
            json: new { email = ApiClient.UniqueEmail(), displayName = "P" }, contentType: "application/json; charset=utf-8");

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(JsonValueKind.Object, (await ApiClient.JsonAsync(response)).ValueKind);
    }
}
