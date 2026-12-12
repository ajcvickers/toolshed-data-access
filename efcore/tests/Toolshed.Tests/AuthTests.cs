using Toolshed.Tests.Support;

namespace Toolshed.Tests;

public class AuthTests(ApiFixture fixture) : ApiTest(fixture)
{
    [Fact]
    public async Task AUTH_1_missing_header_is_401()
    {
        var r = await Api.Get("/members/me", key: null);
        Assert.Equal(401, r.Status);
        Assert.Equal("unauthenticated", r.ProblemType);
    }

    [Fact]
    public async Task AUTH_1_unknown_key_is_401()
    {
        var r = await Api.Get("/members/me", key: "nope");
        Assert.Equal(401, r.Status);
        Assert.Equal("unauthenticated", r.ProblemType);
    }

    [Theory]
    [InlineData("Basic dGVzdA==")]
    [InlineData("Bearer")]
    [InlineData("Bearer ")]
    [InlineData("test-admin-key-0001")]
    public async Task AUTH_1_malformed_header_is_401(string header)
    {
        var r = await Api.Raw(HttpMethod.Get, "/members/me", null, null, authorization: header);
        Assert.Equal(401, r.Status);
    }

    [Fact]
    public async Task AUTH_1_scheme_case_insensitive()
    {
        var r = await Api.Raw(HttpMethod.Get, "/members/me", null, null, authorization: "bEaReR " + ApiFixture.AdminKey);
        Assert.Equal(200, r.Status);
    }

    [Fact]
    public async Task AUTH_1_keys_are_compared_exactly()
    {
        // v0.10 C-16: a key that differs from an issued key only in letter case is unknown.
        var member = await Api.NewMemberAsync();
        Assert.Equal(200, (await Api.Get("/members/me", key: member.Key)).Status);
        foreach (var key in new[] { member.Key.ToUpperInvariant(), member.Key.ToLowerInvariant(), ApiFixture.AdminKey.ToUpperInvariant() })
        {
            Assert.NotEqual(member.Key, key);
            Assert.Equal("unauthenticated", (await Api.Get("/members/me", key: key)).ProblemType);
        }
    }

    [Fact]
    public async Task AUTH_2_builtin_admin_is_an_active_admin_at_start_and_after_reset()
    {
        // v0.10 C-18.
        await Fixture.RestartAsync();
        AssertActiveAdmin(await Api.Get("/members/me"));
        await Api.ResetAsync();
        AssertActiveAdmin(await Api.Get("/members/me"));

        static void AssertActiveAdmin(Resp me)
        {
            Assert.Equal("admin@toolshed.local", me.Str("email"));
            Assert.Equal("admin", me.Str("role"));
            Assert.Equal("active", me.Str("status"));
        }
    }

    [Fact]
    public async Task AUTH_2_admin_me()
    {
        var r = await Api.Get("/members/me");
        Assert.Equal(200, r.Status);
        Assert.Equal("application/json", r.MediaType);
        Assert.Equal("admin@toolshed.local", r.Str("email"));
        Assert.Equal("Administrator", r.Str("displayName"));
        Assert.Equal("admin", r.Str("role"));
        Assert.Equal("active", r.Str("status"));
        Assert.Equal(0, r.Long("balanceCents"));
        Assert.Equal("2026-03-01T10:00:00Z", r.Str("createdAt"));
        Assert.False(string.IsNullOrEmpty(r.Str("id")));
        Assert.False(r.Json.TryGetProperty("apiKey", out _));
        Assert.NotNull(r.ETag);
        Assert.StartsWith("\"", r.ETag);
    }

    [Fact]
    public async Task AUTH_2_admin_key_survives_restart_and_env_is_not_reconsulted()
    {
        await Fixture.RestartAsync(adminKey: "other-key");
        try
        {
            Assert.Equal(200, (await Api.Get("/members/me", key: ApiFixture.AdminKey)).Status);
            Assert.Equal(401, (await Api.Get("/members/me", key: "other-key")).Status);
        }
        finally
        {
            await Fixture.RestartAsync();
        }
    }

    [Fact]
    public async Task AUTH_2_reset_uses_current_env_key()
    {
        await Fixture.RestartAsync(adminKey: "other-key");
        try
        {
            await Api.Post("/_test/reset", key: null);
            Assert.Equal(200, (await Api.Get("/members/me", key: "other-key")).Status);
            Assert.Equal(401, (await Api.Get("/members/me", key: ApiFixture.AdminKey)).Status);
        }
        finally
        {
            await Fixture.RestartAsync();
            await Api.Post("/_test/reset", key: null);
        }
    }

    [Fact]
    public async Task AUTH_1_health_ignores_bad_authorization()
    {
        var r = await Api.Get("/health", key: "garbage");
        Assert.Equal(200, r.Status);
    }

    [Fact]
    public async Task AUTH_1_test_hooks_ignore_bad_authorization()
    {
        var r = await Api.Post("/_test/reset", key: "garbage");
        Assert.Equal(204, r.Status);
    }

    [Fact]
    public async Task AUTH_4_suspended_staff_precedence_in_ledger()
    {
        var s = await Api.NewMemberAsync("staff");
        var m = await Api.NewMemberAsync();
        await Api.SuspendAsync(s.Id);
        Assert.Equal("member-suspended", (await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", "{oops", s.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Pay("nope", 5, key: s.Key)).ProblemType);
        Assert.Equal("forbidden", (await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", "{oops", m.Key)).ProblemType);
        await Api.SuspendAsync(m.Id);
        Assert.Equal(200, (await Api.Statement(m.Id, key: m.Key)).Status);
        Assert.Equal(200, (await Api.Statement(m.Id, key: s.Key)).Status);
    }

    [Fact]
    public async Task AUTH_4_suspended_can_read_not_write()
    {
        var m = await Api.NewMemberAsync();
        await Api.SuspendAsync(m.Id);
        Assert.Equal(200, (await Api.Get("/members/me", key: m.Key)).Status);
        Assert.Equal("member-suspended", (await Api.Post($"/members/{m.Id}/api-key", key: m.Key)).ProblemType);
        var etag = (await Api.Get("/members/me", key: m.Key)).ETag;
        Assert.Equal("member-suspended", (await Api.Patch($"/members/{m.Id}", new { displayName = "X" }, key: m.Key, ifMatch: etag)).ProblemType);
    }

    [Fact]
    public async Task AUTH_4_suspended_caller_stopped()
    {
        var m = await Api.NewMemberAsync();
        await Api.SuspendAsync(m.Id);
        var t = await Api.NewToolAsync();
        Assert.Equal("member-suspended", (await Api.Reserve(t.Id, "x", "y", m.Key)).ProblemType);
    }

    [Fact]
    public async Task AUTH_3_each_role_can_do_everything_the_role_before_it_can()
    {
        var member = await Api.NewMemberAsync();
        var staff = await Api.NewMemberAsync("staff");
        var tool = await Api.NewToolAsync();
        foreach (var key in new[] { member.Key, staff.Key, Support.Api.AdminKey }) // member things
            Assert.Equal(200, (await Api.Get("/tools", key: key)).Status);
        foreach (var key in new[] { staff.Key, Support.Api.AdminKey }) // staff things
            Assert.Equal(200, (await Api.Get("/reports/overdue", key: key)).Status);
        Assert.Equal(201, (await Api.Reserve(tool.Id, "2026-03-10", "2026-03-11", staff.Key)).Status);
    }

    [Fact]
    public async Task AUTH_5_another_members_resources_are_not_found_for_a_member_role_caller()
    {
        var me = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var reservation = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", memberId: other.Id);
        var loan = await Api.WalkInOk((await Api.NewToolAsync()).Id, other.Id, "2026-03-03");
        foreach (var path in new[] { $"/members/{other.Id}", $"/reservations/{reservation}", $"/loans/{loan}",
                     $"/members/{other.Id}/statement?from=2026-01-01&to=2026-12-31" })
        {
            Assert.Equal("not-found", (await Api.Get(path, key: me.Key)).ProblemType);
            Assert.Equal(200, (await Api.Get(path)).Status); // staff and admins see everything
        }
        // Also on endpoints the member role may not use at all: 404 for another member's loan, 403 for their own.
        Assert.Equal("not-found", (await Api.Return(loan, key: me.Key)).ProblemType);
    }

    [Fact]
    public async Task AUTH_6_a_role_too_low_for_the_endpoint_is_forbidden()
    {
        var member = await Api.NewMemberAsync();
        var staff = await Api.NewMemberAsync("staff");
        Assert.Equal("forbidden", (await Api.Post("/tools", new { }, key: member.Key)).ProblemType);
        Assert.Equal("forbidden", (await Api.Get("/members", key: member.Key)).ProblemType);
        Assert.Equal("forbidden", (await Api.Post("/members", new { }, key: staff.Key)).ProblemType);
        var own = await Api.WalkInOk((await Api.NewToolAsync()).Id, member.Id, "2026-03-03");
        Assert.Equal("forbidden", (await Api.Return(own, key: member.Key)).ProblemType);
    }

    // AUTH-1 / AUTH-2: the initial admin key can be any 1 to 100 characters in 0x21-0x7E.
    [Fact]
    public async Task AUTH_1_admin_key_may_be_any_printable_ascii()
    {
        foreach (var key in new[] { "!", "a,b\"c\\d=e;f", new string('~', 100), "Bearer" })
        {
            await Fixture.RestartAsync(adminKey: key);
            try
            {
                Assert.Equal(204, (await Api.Post("/_test/reset", key: null)).Status);
                var r = await Api.Get("/members/me", key: key);
                Assert.True(r.Status == 200, $"key {key}: {r}");
            }
            finally
            {
                await Fixture.RestartAsync();
                await Api.Post("/_test/reset", key: null);
            }
        }
    }
}
