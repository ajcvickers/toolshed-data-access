using Toolshed.Tests.Support;
using static Toolshed.Tests.Support.ApiHelpers;

namespace Toolshed.Tests;

public class MemberTests(ApiFixture fixture) : ApiTest(fixture)
{
    private const string Emoji = "\U0001F600";

    // MEM-1

    [Fact]
    public async Task MEM_1_create_returns_201_with_key_etag_location()
    {
        var r = await Api.Post("/members", new { email = "pat@example.com", displayName = "  Pat " });
        Assert.Equal(201, r.Status);
        var id = r.Str("id");
        Assert.Equal($"/members/{id}", r.Location);
        Assert.NotNull(r.ETag);
        Assert.Matches("^[A-Za-z0-9._~-]{16,128}$", r.Str("apiKey"));
        Assert.Equal("pat@example.com", r.Str("email"));
        Assert.Equal("Pat", r.Str("displayName"));
        Assert.Equal("member", r.Str("role"));
        Assert.Equal("active", r.Str("status"));
        Assert.Equal(0, r.Long("balanceCents"));
        Assert.Equal("2026-03-01T10:00:00Z", r.Str("createdAt"));

        var me = await Api.Get("/members/me", key: r.Str("apiKey"));
        Assert.Equal(200, me.Status);
        Assert.Equal(id, me.Str("id"));
        Assert.Equal(r.ETag, me.ETag);
    }

    [Fact]
    public async Task MEM_1_role_null_defaults_member_and_admin_can_create_staff()
    {
        Assert.Equal("member", (await Api.Post("/members", new { email = "a@x", displayName = "A", role = (string?)null })).Str("role"));
        Assert.Equal("staff", (await Api.Post("/members", new { email = "b@x", displayName = "B", role = "staff" })).Str("role"));
    }

    [Fact]
    public async Task MEM_1_status_is_read_only()
    {
        var r = await Api.Post("/members", new { email = "a@x", displayName = "A", status = "suspended", balanceCents = 5 });
        Assert.Equal("active", r.Str("status"));
        Assert.Equal(0, r.Long("balanceCents"));
    }

    [Fact]
    public async Task MEM_1_non_admin_forbidden_even_with_invalid_body()
    {
        var staff = await Api.NewMemberAsync("staff");
        var r = await Api.Post("/members", new { email = 5 }, key: staff.Key);
        Assert.Equal(403, r.Status);
        Assert.Equal("forbidden", r.ProblemType);
    }

    [Fact]
    public async Task MEM_2_duplicate_email_case_insensitive()
    {
        await Api.Post("/members", new { email = "pat@example.com", displayName = "Pat" });
        var r = await Api.Post("/members", new { email = "PAT@example.com", displayName = "Pat 2" });
        Assert.Equal(409, r.Status);
        Assert.Equal("duplicate-email", r.ProblemType);
    }

    [Theory]
    [InlineData("a@@b")]
    [InlineData("@b")]
    [InlineData("a@")]
    [InlineData("ab")]
    [InlineData("")]
    public async Task MEM_2_email_rules(string email)
    {
        var r = await Api.Post("/members", new { email, displayName = "A" });
        Assert.Equal(400, r.Status);
        Assert.Equal(["email"], r.ErrorKeys);
    }

    [Theory]
    [InlineData("x@b")]
    [InlineData("x@localhost")]
    [InlineData("a..b@example.com")]
    [InlineData("x y@example.com")]
    [InlineData("josé@exämple.com")]
    [InlineData("用户@例子.中国")]
    [InlineData(" x@b ")]
    public async Task MEM_2_any_email_meeting_the_rules_is_accepted_and_returned_as_given(string email)
    {
        // v0.10 C-19: the listed rules are the whole of the email validation.
        var r = await Api.Post("/members", new { email, displayName = "A" });
        Assert.Equal(201, r.Status);
        Assert.Equal(email, r.Str("email"));
        Assert.Equal(email, (await Api.Get($"/members/{r.Str("id")}")).Str("email"));
    }

    [Fact]
    public async Task MEM_2_email_length_in_code_points()
    {
        var ok = Repeat(Emoji, 250) + "@x.y";   // 254 code points
        Assert.Equal(201, (await Api.Post("/members", new { email = ok, displayName = "A" })).Status);
        var tooLong = Repeat("a", 251) + "@x.y"; // 255
        Assert.Equal(["email"], (await Api.Post("/members", new { email = tooLong, displayName = "A" })).ErrorKeys);
    }

    [Fact]
    public async Task MEM_2_case_insensitive_supplementary()
    {
        Assert.Equal(201, (await Api.Post("/members", new { email = "\U00010400q@x", displayName = "\U00010400Zed" })).Status);
        var dup = await Api.Post("/members", new { email = "\U00010428Q@X", displayName = "B" });
        Assert.Equal("duplicate-email", dup.ProblemType);
        var q = await Api.Get("/members?q=" + Uri.EscapeDataString("\U00010428zED"));
        Assert.Single(q.Items);
        var q2 = await Api.Get("/members?q=" + Uri.EscapeDataString("\U00010428Q@x"));
        Assert.Single(q2.Items);
    }

    [Fact]
    public async Task MEM_3_display_name_rules()
    {
        Assert.Equal(["displayName"], (await Api.Post("/members", new { email = "a@x", displayName = "   " })).ErrorKeys);
        Assert.Equal(["displayName"], (await Api.Post("/members", new { email = "a@x", displayName = Repeat("a", 101) })).ErrorKeys);
        var r = await Api.Post("/members", new { email = "a@x", displayName = " " + Repeat(Emoji, 100) + " " });
        Assert.Equal(201, r.Status);
        Assert.Equal(Repeat(Emoji, 100), r.Str("displayName"));
    }

    [Theory]
    [InlineData(0x001C, 201)]
    [InlineData(0x001F, 201)]
    [InlineData(0x200B, 201)]
    [InlineData(0xFEFF, 201)]
    [InlineData(0x180E, 201)]
    [InlineData(0x0085, 400)]
    [InlineData(0x3000, 400)]
    [InlineData(0x2028, 400)]
    [InlineData(0x1680, 400)]
    [InlineData(0x00A0, 400)]
    public async Task MEM_3_display_name_whitespace_set(int code, int expected)
    {
        var name = ((char)code).ToString();
        var r = await Api.Post("/members", new { email = "w@x", displayName = name });
        Assert.True(expected == r.Status, $"{code:X4}: {r}");
    }

    [Fact]
    public async Task MEM_1_concurrent_same_email_one_wins()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            Api.Post("/members", new { email = "race@example.com", displayName = $"R{i}" })));
        Assert.Single(results, r => r.Status == 201);
        Assert.All(results.Where(r => r.Status != 201), r => Assert.Equal("duplicate-email", r.ProblemType));
    }

    [Fact]
    public async Task MEM_4_me_if_none_match_304()
    {
        var etag = (await Api.Get("/members/me")).ETag!;
        var r = await Api.Get("/members/me", ifNoneMatch: " " + etag + " ");
        Assert.Equal(304, r.Status);
        Assert.Equal("", r.RawBody);
        Assert.Equal(etag, r.ETag);
    }

    // MEM-5

    [Fact]
    public async Task MEM_5_member_sees_self_not_others()
    {
        var a = await Api.NewMemberAsync();
        var b = await Api.NewMemberAsync();
        var own = await Api.Get($"/members/{a.Id}", key: a.Key);
        Assert.Equal(200, own.Status);
        Assert.Equal(a.ETag, own.ETag);
        Assert.Equal(404, (await Api.Get($"/members/{b.Id}", key: a.Key)).Status);
        Assert.Equal(200, (await Api.Get($"/members/{a.Id}")).Status);
    }

    [Fact]
    public async Task MEM_5_unknown_id_404_and_304_on_match()
    {
        Assert.Equal("not-found", (await Api.Get("/members/nope")).ProblemType);
        var a = await Api.NewMemberAsync();
        Assert.Equal(304, (await Api.Get($"/members/{a.Id}", ifNoneMatch: a.ETag)).Status);
    }

    // MEM-6

    [Fact]
    public async Task MEM_6_list_requires_staff()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Get("/members", key: m.Key)).ProblemType);
        var s = await Api.NewMemberAsync("staff");
        Assert.Equal(200, (await Api.Get("/members", key: s.Key)).Status);
    }

    [Fact]
    public async Task MEM_6_list_sorted_and_paginates()
    {
        var ids = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            await Api.SetClockAsync($"2026-03-01T10:00:0{i + 1}Z");
            ids.Add((await Api.NewMemberAsync()).Id);
        }
        var seen = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var r = await Api.Get("/members?limit=2" + (cursor is null ? "" : "&cursor=" + cursor));
            Assert.Equal(200, r.Status);
            seen.AddRange(r.Items.Select(i => i.GetProperty("id").GetString()!));
            cursor = r.NextCursor;
            pages++;
        } while (cursor is not null);
        Assert.Equal(3, pages);
        Assert.Equal(6, seen.Count); // admin + 5
        Assert.Equal(ids, seen.Skip(1));
        Assert.Equal(seen.Distinct().Count(), seen.Count);
    }

    [Fact]
    public async Task MEM_6_ties_on_createdAt_break_by_id()
    {
        for (var i = 0; i < 4; i++) await Api.NewMemberAsync();
        var items = (await Api.Get("/members?limit=100")).Items;
        var sameSecond = items.Where(i => i.GetProperty("createdAt").GetString() == items[1].GetProperty("createdAt").GetString())
            .Select(i => i.GetProperty("id").GetString()!).ToList();
        Assert.Equal(sameSecond.Order(StringComparer.Ordinal), sameSecond);
    }

    [Fact]
    public async Task MEM_6_filters_role_status_q()
    {
        var staff = await Api.NewMemberAsync("staff", email: "boss@example.com", displayName: "Patricia");
        var member = await Api.NewMemberAsync(email: "pat@example.com", displayName: "Someone");
        await Api.SuspendAsync(member.Id);

        var byRole = await Api.Get("/members?role=staff&role=admin");
        Assert.Equal(2, byRole.Items.Length);
        var byStatus = await Api.Get("/members?status=suspended");
        Assert.Equal([member.Id], byStatus.Items.Select(i => i.GetProperty("id").GetString()));
        var byQ = await Api.Get("/members?q=PAT");
        Assert.Equal([staff.Id, member.Id], byQ.Items.Select(i => i.GetProperty("id").GetString()));
        var combined = await Api.Get("/members?q=pat&role=staff");
        Assert.Equal([staff.Id], combined.Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Equal(3, (await Api.Get("/members?q=")).Items.Length); // empty q is the same as no q
    }

    [Fact]
    public async Task MEM_6_q_is_literal()
    {
        var pct = await Api.NewMemberAsync(displayName: "100% sure");
        var under = await Api.NewMemberAsync(displayName: "a_b");
        await Api.NewMemberAsync(displayName: "plain");
        Assert.Equal([pct.Id], (await Api.Get("/members?q=%25")).Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Equal([under.Id], (await Api.Get("/members?q=_")).Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Empty((await Api.Get("/members?q=%5C")).Items);
    }

    [Fact]
    public async Task MEM_6_invalid_filters_keyed()
    {
        var r = await Api.Get("/members?role=boss&status=x&q=a&q=b&limit=0");
        Assert.Equal(["limit", "q", "role", "status"], r.ErrorKeys);
    }

    // MEM-7

    [Fact]
    public async Task MEM_7_patch_needs_if_match()
    {
        var a = await Api.NewMemberAsync();
        var b = await Api.NewMemberAsync();
        Assert.Equal("precondition-required", (await Api.Patch($"/members/{a.Id}", new { displayName = "X" })).ProblemType);
        Assert.Equal("precondition-required", (await Api.Patch($"/members/{a.Id}", new { displayName = "X" }, ifMatch: " ")).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Patch($"/members/{a.Id}", new { displayName = "X" }, ifMatch: "\"999\"")).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Patch($"/members/{a.Id}", new { displayName = "X" }, ifMatch: "*")).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Patch($"/members/{a.Id}", new { displayName = "X" }, ifMatch: "W/" + a.ETag)).ProblemType);
        Assert.Equal(200, (await Api.Patch($"/members/{a.Id}", new { displayName = "X" }, ifMatch: " " + a.ETag + " ")).Status);
        _ = b;
    }

    [Fact]
    public async Task MEM_7_patch_display_name_changes_etag_noop_keeps_it()
    {
        var a = await Api.NewMemberAsync();
        var r = await Api.Patch($"/members/{a.Id}", new { displayName = "  New  ", email = "ignored@x", id = "x" }, ifMatch: a.ETag);
        Assert.Equal(200, r.Status);
        Assert.Equal("New", r.Str("displayName"));
        Assert.NotEqual(a.ETag, r.ETag);
        Assert.NotEqual("ignored@x", r.Str("email"));
        var again = await Api.Patch($"/members/{a.Id}", new { displayName = "New" }, ifMatch: r.ETag);
        Assert.Equal(r.ETag, again.ETag);
        var empty = await Api.Patch($"/members/{a.Id}", new { }, ifMatch: r.ETag);
        Assert.Equal(r.ETag, empty.ETag);
        Assert.Equal(r.ETag, (await Api.Get($"/members/{a.Id}")).ETag);
    }

    [Fact]
    public async Task MEM_7_display_name_is_stored_trimmed_on_patch()
    {
        // v0.10 C-17: MEM-3's trimming applies to PATCH as well as to create.
        var a = await Api.NewMemberAsync();
        var r = await Api.Patch($"/members/{a.Id}", new { displayName = " \t Robin  " }, ifMatch: a.ETag);
        Assert.Equal(200, r.Status);
        Assert.Equal("Robin", r.Str("displayName"));
        Assert.Equal("Robin", (await Api.Get($"/members/{a.Id}")).Str("displayName"));
        Assert.Equal(["displayName"], (await Api.Patch($"/members/{a.Id}", new { displayName = "   " }, ifMatch: r.ETag)).ErrorKeys);
    }

    [Fact]
    public async Task MEM_7_merge_patch_media_type_accepted()
    {
        var a = await Api.NewMemberAsync();
        var r = await Api.Raw(HttpMethod.Patch, $"/members/{a.Id}", "{\"displayName\":\"Y\"}", ApiFixture.AdminKey,
            contentType: "application/merge-patch+json", ifMatch: a.ETag);
        Assert.Equal(200, r.Status);
    }

    [Fact]
    public async Task MEM_7_member_patching_role_or_status_forbidden()
    {
        var a = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Patch($"/members/{a.Id}", new { role = "admin" }, key: a.Key, ifMatch: a.ETag)).ProblemType);
        Assert.Equal("forbidden", (await Api.Patch($"/members/{a.Id}", new { role = (string?)null }, key: a.Key, ifMatch: a.ETag)).ProblemType);
        Assert.Equal("forbidden", (await Api.Patch($"/members/{a.Id}", new { status = 5 }, key: a.Key, ifMatch: a.ETag)).ProblemType);
        Assert.Equal("forbidden", (await Api.Patch($"/members/{a.Id}", new { status = "bogus" }, key: a.Key, ifMatch: a.ETag)).ProblemType);
        var same = await Api.Patch($"/members/{a.Id}", new { role = "member", status = "active", displayName = "Me" }, key: a.Key, ifMatch: a.ETag);
        Assert.Equal(200, same.Status);
    }

    [Fact]
    public async Task MEM_7_forbidden_before_precondition()
    {
        var a = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Patch($"/members/{a.Id}", new { role = "admin" }, key: a.Key)).ProblemType);
    }

    [Fact]
    public async Task MEM_7_staff_patching_other_forbidden_member_other_404()
    {
        var s = await Api.NewMemberAsync("staff");
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Patch($"/members/{m.Id}", new { displayName = "X" }, key: s.Key, ifMatch: m.ETag)).ProblemType);
        Assert.Equal("not-found", (await Api.Patch($"/members/{other.Id}", new { displayName = "X" }, key: m.Key, ifMatch: other.ETag)).ProblemType);
        Assert.Equal(200, (await Api.Patch($"/members/{s.Id}", new { displayName = "Me" }, key: s.Key, ifMatch: s.ETag)).Status);
    }

    [Fact]
    public async Task MEM_7_validation()
    {
        var a = await Api.NewMemberAsync();
        var r = await Api.Patch($"/members/{a.Id}", new { displayName = (string?)null, role = "Admin", status = (string?)null }, ifMatch: a.ETag);
        Assert.Equal(["displayName", "role", "status"], r.ErrorKeys);
        Assert.Equal(["displayName"], (await Api.Patch($"/members/{a.Id}", new { displayName = " " }, ifMatch: a.ETag)).ErrorKeys);
    }

    [Fact]
    public async Task MEM_7_admin_changes_role_and_status()
    {
        var a = await Api.NewMemberAsync();
        var r = await Api.Patch($"/members/{a.Id}", new { role = "staff", status = "suspended" }, ifMatch: a.ETag);
        Assert.Equal("staff", r.Str("role"));
        Assert.Equal("suspended", r.Str("status"));
    }

    [Fact]
    public async Task MEM_7_builtin_admin_protected()
    {
        var me = await Api.Get("/members/me");
        var id = me.Str("id");
        Assert.Equal("protected-member", (await Api.Patch($"/members/{id}", new { role = "member" }, ifMatch: me.ETag)).ProblemType);
        Assert.Equal("protected-member", (await Api.Patch($"/members/{id}", new { status = "suspended" }, ifMatch: me.ETag)).ProblemType);
        Assert.Equal(200, (await Api.Patch($"/members/{id}", new { role = "admin", displayName = "Boss" }, ifMatch: me.ETag)).Status);
    }

    [Fact]
    public async Task MEM_7_concurrent_patches_one_wins()
    {
        var a = await Api.NewMemberAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Api.Patch($"/members/{a.Id}", new { displayName = $"Name {i}" }, ifMatch: a.ETag)));
        Assert.Single(results, r => r.Status == 200);
        Assert.All(results.Where(r => r.Status != 200), r => Assert.Equal("precondition-failed", r.ProblemType));
    }

    [Fact]
    public async Task MEM_7_admin_rules()
    {
        Assert.Equal("duplicate-email", (await Api.Post("/members", new { email = "ADMIN@toolshed.LOCAL", displayName = "X" })).ProblemType);
        var a2 = await Api.NewMemberAsync("admin");
        var builtIn = await Api.Get("/members/me");
        Assert.Equal("protected-member", (await Api.Patch($"/members/{builtIn.Str("id")}", new { role = "staff" }, key: a2.Key, ifMatch: builtIn.ETag)).ProblemType);
        // validation beats protected-member
        Assert.Equal(["displayName"], (await Api.Patch($"/members/{builtIn.Str("id")}", new { role = "staff", displayName = "" }, key: a2.Key, ifMatch: builtIn.ETag)).ErrorKeys);
        await Api.SuspendAsync(a2.Id);
        Assert.Equal("member-suspended", (await Api.Post("/members", new { email = 5 }, key: a2.Key)).ProblemType);
        var mixed = await Api.Post("/members", new { email = "MiXeD@Example.COM", displayName = "x" });
        Assert.Equal("MiXeD@Example.COM", mixed.Str("email"));
    }

    [Fact]
    public async Task MEM_7_patch_member_edge_cases()
    {
        var s = await Api.NewMemberAsync("staff");
        // Staff sending its current role/status + invalid displayName: not 403, but 400 displayName.
        var r = await Api.Patch($"/members/{s.Id}", new { role = "staff", status = "active", displayName = "" }, key: s.Key, ifMatch: s.ETag);
        Assert.Equal(["displayName"], r.ErrorKeys);
        // Staff self-promoting: 403 even without If-Match.
        Assert.Equal("forbidden", (await Api.Patch($"/members/{s.Id}", new { role = "admin" }, key: s.Key)).ProblemType);
        // Non-object body as admin with good If-Match: validation.
        var a = await Api.NewMemberAsync();
        var arr = await Api.Raw(HttpMethod.Patch, $"/members/{a.Id}", "[1]", ApiFixture.AdminKey, ifMatch: a.ETag);
        Assert.Equal("validation", arr.ProblemType);
        // Empty body: validation.
        var empty = await Api.Raw(HttpMethod.Patch, $"/members/{a.Id}", "", ApiFixture.AdminKey, ifMatch: a.ETag);
        Assert.Equal("validation", empty.ProblemType);
        // Unknown id longer than 64 chars: 404.
        Assert.Equal("not-found", (await Api.Patch("/members/" + Repeat("z", 300), new { displayName = "x" }, ifMatch: a.ETag)).ProblemType);
        Assert.Equal("not-found", (await Api.Get("/members/" + Repeat("z", 300) + "/statement?from=2026-01-01&to=2026-01-02")).ProblemType);
    }

    // MEM-8

    [Fact]
    public async Task MEM_8_rotate_own_key()
    {
        var a = await Api.NewMemberAsync();
        var r = await Api.Post($"/members/{a.Id}/api-key", key: a.Key);
        Assert.Equal(200, r.Status);
        var newKey = r.Str("apiKey");
        Assert.Matches("^[A-Za-z0-9._~-]{16,128}$", newKey);
        Assert.Equal(401, (await Api.Get("/members/me", key: a.Key)).Status);
        var me = await Api.Get("/members/me", key: newKey);
        Assert.Equal(200, me.Status);
        Assert.Equal(a.ETag, me.ETag);
    }

    [Fact]
    public async Task MEM_8_admin_rotates_anyone_staff_other_forbidden_member_other_404()
    {
        var s = await Api.NewMemberAsync("staff");
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        Assert.Equal(200, (await Api.Post($"/members/{m.Id}/api-key")).Status);
        Assert.Equal("forbidden", (await Api.Post($"/members/{other.Id}/api-key", key: s.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Post($"/members/{s.Id}/api-key", key: other.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Post("/members/nope/api-key")).ProblemType);
    }

    [Fact]
    public async Task MEM_8_admin_key_rotation_survives_restart()
    {
        var me = await Api.Get("/members/me");
        var newKey = (await Api.Post($"/members/{me.Str("id")}/api-key")).Str("apiKey");
        await Fixture.RestartAsync();
        Assert.Equal(200, (await Api.Get("/members/me", key: newKey)).Status);
        Assert.Equal(401, (await Api.Get("/members/me", key: ApiFixture.AdminKey)).Status);
    }

    [Fact]
    public async Task MEM_8_member_visibility_and_rotation()
    {
        var s = await Api.NewMemberAsync("staff");
        var m = await Api.NewMemberAsync();
        Assert.Equal(200, (await Api.Get($"/members/{m.Id}", key: s.Key)).Status);
        Assert.Equal(200, (await Api.Statement(m.Id, key: s.Key)).Status);
        Assert.Equal(200, (await Api.Post($"/members/{s.Id}/api-key", key: s.Key)).Status);
        var rot = await Api.Post($"/members/{m.Id}/api-key");
        Assert.Equal(401, (await Api.Get("/members/me", key: m.Key)).Status);
        Assert.Equal(200, (await Api.Get("/members/me", key: rot.Str("apiKey"))).Status);
        var me = await Api.Get("/members/me", key: rot.Str("apiKey"), ifNoneMatch: m.ETag);
        Assert.Equal(304, me.Status);
        Assert.Equal(m.ETag, me.ETag);
    }

    // MEM-6: q is not trimmed (a leading or trailing space is literal) and a percent-encoded + is a literal plus.
    [Fact]
    public async Task MEM_6_q_is_not_trimmed_and_an_encoded_plus_is_literal()
    {
        var pat = await Api.NewMemberAsync(displayName: "Pat Smith");
        await Api.NewMemberAsync(displayName: "Patrick");
        Assert.Equal([pat.Id], (await Api.Get("/members?q=%20smith")).ItemIds);
        Assert.Empty((await Api.Get("/members?q=smith%20")).Items);
        Assert.Equal([pat.Id], (await Api.Get("/members?q=" + Uri.EscapeDataString("T S"))).ItemIds);
        var plus = await Api.NewMemberAsync(email: "a+tag@example.com");
        Assert.Equal([plus.Id], (await Api.Get("/members?q=%2Btag")).ItemIds);
    }

    // MEM-1 / MEM-2 / MEM-3: an admin created through POST /members can create members; a 254-character email is fine;
    // a null or missing required property and a role of the wrong type are keyed.
    [Fact]
    public async Task MEM_1_a_created_admin_can_create_members_and_missing_or_mistyped_inputs_are_keyed()
    {
        var a = await Api.Post("/members", new { email = "boss@x", displayName = "Boss", role = "admin" });
        Assert.Equal(201, a.Status);
        Assert.Equal("admin", a.Str("role"));
        Assert.Equal(201, (await Api.Post("/members", new { email = "c@d", displayName = "C" }, key: a.Str("apiKey"))).Status);
        var ok254 = new string('a', 250) + "@x.y";
        Assert.Equal(201, (await Api.Post("/members", new { email = ok254, displayName = "A" })).Status);
        Assert.Equal(["email"], (await Api.Post("/members", new { email = (string?)null, displayName = "A" })).ErrorKeys);
        Assert.Equal(["email"], (await Api.Post("/members", new { displayName = "A" })).ErrorKeys);
        Assert.Equal(["displayName"], (await Api.Post("/members", new { email = "q@q" })).ErrorKeys);
        Assert.Equal(["role"], (await Api.Post("/members", new { email = "q@q", displayName = "Q", role = 1 })).ErrorKeys);
    }

    // MEM-7: an admin other than the built-in one may demote themselves; staff may not change their own status or role;
    // the built-in admin sending its unchanged status and role is fine.
    [Fact]
    public async Task MEM_7_admin_may_demote_self_staff_may_not_change_own_role_or_status()
    {
        var a = await Api.NewMemberAsync("admin");
        var me = await Api.Get("/members/me", key: a.Key);
        var p = await Api.Patch($"/members/{me.Str("id")}", new { role = "member" }, key: a.Key, ifMatch: me.ETag);
        Assert.Equal(200, p.Status);
        Assert.Equal("member", p.Str("role"));
        var s = await Api.NewMemberAsync("staff");
        Assert.Equal("forbidden", (await Api.Patch($"/members/{s.Id}", new { status = "suspended" }, key: s.Key, ifMatch: s.ETag)).ProblemType);
        Assert.Equal("forbidden", (await Api.Patch($"/members/{s.Id}", new { role = "member" }, key: s.Key, ifMatch: s.ETag)).ProblemType);
        var bi = await Api.Get("/members/me");
        Assert.Equal(200, (await Api.Patch($"/members/{bi.Str("id")}", new { status = "active", role = "admin" }, ifMatch: bi.ETag)).Status);
    }

    // MEM-7: a member sending their current role and status changes nothing (ETag kept); wrong types and lengths are keyed.
    [Fact]
    public async Task MEM_7_current_role_and_status_keep_the_etag_and_wrong_types_are_keyed()
    {
        var m = await Api.NewMemberAsync();
        var r = await Api.Patch($"/members/{m.Id}", new { role = "member", status = "active" }, key: m.Key, ifMatch: m.ETag);
        Assert.Equal(200, r.Status);
        Assert.Equal(m.ETag, r.ETag);
        Assert.Equal(["displayName", "role"], (await Api.Patch($"/members/{m.Id}", new { displayName = 5, role = 5 }, ifMatch: m.ETag)).ErrorKeys);
        Assert.Equal(["displayName"], (await Api.Patch($"/members/{m.Id}", new { displayName = new string('a', 101) }, ifMatch: m.ETag)).ErrorKeys);
        var ok = await Api.Patch($"/members/{m.Id}", new { displayName = new string('a', 100) }, key: m.Key, ifMatch: m.ETag);
        Assert.Equal(200, ok.Status);
    }
}
