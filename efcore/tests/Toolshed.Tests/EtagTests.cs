using Toolshed.Tests.Support;

namespace Toolshed.Tests;

/// <summary>Optimistic concurrency (ETAG-*) rules that are not about one resource's own behaviour.</summary>
public class EtagTests(ApiFixture fixture) : ApiTest(fixture)
{
    [Fact]
    public async Task ETAG_1_return_changes_the_tool_etag_only_when_the_condition_changes()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync(new { condition = "good" });
        var same = await Api.WalkInOk(t.Id, m.Id, "2026-03-03");
        Assert.Equal(200, (await Api.Post($"/loans/{same}/return", new { condition = "good" })).Status);
        Assert.Equal(t.ETag, (await Api.Get($"/tools/{t.Id}")).ETag);

        var changed = await Api.WalkInOk(t.Id, m.Id, "2026-03-03");
        Assert.Equal(200, (await Api.Post($"/loans/{changed}/return", new { condition = "worn" })).Status);
        Assert.NotEqual(t.ETag, (await Api.Get($"/tools/{t.Id}")).ETag);
    }

    [Fact]
    public async Task ETAG_2_another_members_etag_does_not_match()
    {
        var a = await Api.NewMemberAsync();
        var b = await Api.NewMemberAsync();
        var r = await Api.Patch($"/members/{b.Id}", new { displayName = "x" }, ifMatch: a.ETag);
        Assert.Equal(412, r.Status);
        Assert.Equal("precondition-failed", r.ProblemType);
    }

    [Fact]
    public async Task ETAG_2_another_tools_etag_does_not_match()
    {
        var a = await Api.NewToolAsync();
        var b = await Api.NewToolAsync();
        Assert.Equal("precondition-failed", (await Api.Patch($"/tools/{b.Id}", new { name = "x" }, ifMatch: a.ETag)).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Delete($"/tools/{b.Id}", ifMatch: a.ETag)).ProblemType);
        Assert.Equal(200, (await Api.Get($"/tools/{b.Id}", ifNoneMatch: a.ETag)).Status);
    }

    [Fact]
    public async Task ETAG_3_weak_star_or_list_gives_200()
    {
        var etag = (await Api.Get("/members/me")).ETag!;
        foreach (var header in new[] { "W/" + etag, "*", etag + ", \"x\"", "\"other\"" })
        {
            var r = await Api.Get("/members/me", ifNoneMatch: header);
            Assert.Equal(200, r.Status);
        }
    }

    // ETAG-1: a tool's ETag changes whenever any of its properties changes, including description null -> "" and back.
    [Fact]
    public async Task ETAG_1_every_tool_property_change_moves_the_etag_including_null_to_empty_description()
    {
        var t = await Api.NewToolAsync();
        var r1 = await Api.Patch($"/tools/{t.Id}", new { description = "" }, ifMatch: t.ETag);
        Assert.Equal(200, r1.Status);
        Assert.Equal("", r1.Str("description"));
        Assert.NotEqual(t.ETag, r1.ETag);
        Assert.Equal("", (await Api.Get($"/tools/{t.Id}")).Str("description"));
        var r2 = await Api.Patch($"/tools/{t.Id}", new { description = (string?)null }, ifMatch: r1.ETag);
        Assert.Equal(200, r2.Status);
        Assert.NotEqual(r1.ETag, r2.ETag);
        // condition, category, fees, tags and assetTag each change the ETag
        var e = r2.ETag;
        foreach (var patch in new object[] { new { condition = "worn" }, new { category = "garden" }, new { dailyFeeCents = 1 }, new { depositCents = 2 }, new { tags = new[] { "x" } }, new { assetTag = "NEW-0001" } })
        {
            var p = await Api.Patch($"/tools/{t.Id}", patch, ifMatch: e);
            Assert.Equal(200, p.Status);
            Assert.NotEqual(e, p.ETag);
            e = p.ETag;
        }
        // tags [] from ["x"] is a change; then [] again is not
        var empty = await Api.Patch($"/tools/{t.Id}", new { tags = Array.Empty<string>() }, ifMatch: e);
        Assert.Equal(0, empty.Json.GetProperty("tags").GetArrayLength());
        Assert.NotEqual(e, empty.ETag);
        var again = await Api.Patch($"/tools/{t.Id}", new { tags = Array.Empty<string>(), description = (string?)null }, ifMatch: empty.ETag);
        Assert.Equal(empty.ETag, again.ETag);
    }

    // ETAG-1 / §3: a member's ETag ignores balance changes; balanceCents is in list, GET, PATCH and /members/me responses;
    // role and status changes move the ETag.
    [Fact]
    public async Task ETAG_1_member_etag_ignores_balance_which_appears_in_every_member_response()
    {
        var m = await Api.NewMemberAsync();
        await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-03"); // 600 rental
        Assert.Equal(201, (await Api.Pay(m.Id, 100)).Status);
        var g = await Api.Get($"/members/{m.Id}");
        Assert.Equal(m.ETag, g.ETag);
        Assert.Equal(500, g.Long("balanceCents"));
        Assert.Equal(304, (await Api.Get($"/members/{m.Id}", ifNoneMatch: m.ETag)).Status);
        var list = await Api.Get("/members?limit=100");
        Assert.Equal(500, list.Items.Single(i => i.GetProperty("id").GetString() == m.Id).GetProperty("balanceCents").GetInt64());
        var p = await Api.Patch($"/members/{m.Id}", new { displayName = "Changed" }, ifMatch: m.ETag);
        Assert.Equal(500, p.Long("balanceCents"));
        var me = await Api.Get("/members/me", key: m.Key);
        Assert.Equal(500, me.Long("balanceCents"));
        var r = await Api.Patch($"/members/{m.Id}", new { role = "staff" }, ifMatch: p.ETag);
        Assert.NotEqual(p.ETag, r.ETag);
        var s = await Api.Patch($"/members/{m.Id}", new { status = "suspended" }, ifMatch: r.ETag);
        Assert.NotEqual(r.ETag, s.ETag);
        Assert.Equal(s.ETag, (await Api.Get($"/members/{m.Id}")).ETag);
    }

    // ETAG-2: an If-Match list (even one containing the current ETag), * and W/ give 412; whitespace only gives 428;
    // surrounding whitespace around the current ETag is removed.
    [Fact]
    public async Task ETAG_2_if_match_lists_star_weak_and_whitespace()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal("precondition-failed", (await Api.Patch($"/members/{m.Id}", new { displayName = "x" }, ifMatch: m.ETag + ", " + m.ETag)).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Patch($"/members/{m.Id}", new { displayName = "x" }, ifMatch: "\"zz\", " + m.ETag)).ProblemType);
        var t = await Api.NewToolAsync();
        Assert.Equal("precondition-failed", (await Api.Patch($"/tools/{t.Id}", new { name = "x" }, ifMatch: t.ETag + "," + t.ETag)).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Delete($"/tools/{t.Id}", ifMatch: "\"zz\", " + t.ETag)).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Delete($"/tools/{t.Id}", ifMatch: "*")).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Delete($"/tools/{t.Id}", ifMatch: "W/" + t.ETag)).ProblemType);
        Assert.Equal("precondition-required", (await Api.Delete($"/tools/{t.Id}", ifMatch: " ")).ProblemType);
        Assert.Equal(204, (await Api.Delete($"/tools/{t.Id}", ifMatch: "  " + t.ETag + "  ")).Status);
    }

    // ETAG-3 on tools: weak, * and list give 200; the current ETag with surrounding whitespace gives 304 with the ETag and no body.
    // ETAG-1: the ETag is strong and quoted.
    [Fact]
    public async Task ETAG_3_tool_if_none_match_variants_and_strong_etag_shape()
    {
        var u = await Api.NewToolAsync();
        foreach (var h in new[] { "W/" + u.ETag, "*", u.ETag + ", \"x\"" })
            Assert.Equal(200, (await Api.Get($"/tools/{u.Id}", ifNoneMatch: h)).Status);
        var nm = await Api.Get($"/tools/{u.Id}", ifNoneMatch: " " + u.ETag);
        Assert.Equal(304, nm.Status);
        Assert.Equal(u.ETag, nm.ETag);
        Assert.Equal("", nm.RawBody);
        Assert.DoesNotContain("W/", u.ETag);
        Assert.Matches("^\".*\"$", u.ETag!);
    }
}
