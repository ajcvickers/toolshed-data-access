using Toolshed.Tests.Support;

namespace Toolshed.Tests;

/// <summary>Pagination (§9) across the list endpoints: limits, cursor walks and cursor validity.</summary>
public class PagingTests(ApiFixture fixture) : ApiTest(fixture)
{
    private static string[] Ids(Resp r) => r.Items.Select(i => i.GetProperty("id").GetString()!).ToArray();

    private static readonly string LongestName = ApiHelpers.Repeat("\U0010FFFD", 100); // 400 UTF-8 bytes

    private async Task<List<string>> WalkAfterRenamingAnchorAsync(string sort, string anchorName, string renameTo)
    {
        var anchor = await Api.NewToolAsync(new { name = anchorName });
        var first = await Api.Get($"/tools?limit=1&sort={sort}");
        Assert.Equal(anchor.Id, first.Items[0].GetProperty("id").GetString());
        Assert.Equal(200, (await Api.Patch($"/tools/{anchor.Id}", new { name = renameTo }, ifMatch: anchor.ETag)).Status);
        var seen = new List<string>();
        for (var cursor = first.NextCursor; cursor is not null;)
        {
            var page = await Api.Get($"/tools?limit=1&sort={sort}&cursor={cursor}");
            Assert.Equal(200, page.Status);
            seen.AddRange(page.Items.Select(i => i.GetProperty("id").GetString()!));
            cursor = page.NextCursor;
        }
        return seen;
    }

    // PAGE-1: limits, nextCursor null iff no more; boundaries.
    [Theory]
    [InlineData("/tools")]
    [InlineData("/members")]
    [InlineData("/reservations")]
    [InlineData("/loans")]
    public async Task PAGE_1_limit_validation_on_every_list(string path)
    {
        foreach (var bad in new[] { "0", "101", "1.5", "-1", "", "abc", "+5", "1e1", "99999999999999999999999" })
            Assert.Equal(["limit"], (await Api.Get($"{path}?limit={Uri.EscapeDataString(bad)}")).ErrorKeys);
        Assert.Equal(["limit"], (await Api.Get($"{path}?limit=1&limit=1")).ErrorKeys);
        Assert.Equal(200, (await Api.Get($"{path}?limit=100")).Status);
        Assert.Equal(200, (await Api.Get($"{path}?limit=001")).Status);
        Assert.Equal("invalid-cursor", (await Api.Get($"{path}?cursor=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"{path}?cursor=short")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"{path}?cursor=" + new string('a', 600))).ProblemType);
    }

    [Fact]
    public async Task PAGE_1_every_page_before_the_last_is_full_on_every_list()
    {
        // v0.10 C-13: a page with a non-null nextCursor holds exactly `limit` items. Walk asserts it on every page.
        for (var i = 0; i < 7; i++)
        {
            var member = await Api.NewMemberAsync();
            await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-12", member.Key);
            await Api.WalkInOk((await Api.NewToolAsync()).Id, member.Id, "2026-03-05");
        }
        Assert.Equal(8, (await Api.Walk("/members", 3)).Count);       // seven members and the admin
        Assert.Equal(14, (await Api.Walk("/tools", 3)).Count);
        Assert.Equal(7, (await Api.Walk("/reservations", 3)).Count);
        Assert.Equal(7, (await Api.Walk("/loans", 3)).Count);

        // Without limit, pages hold 20.
        for (var i = 0; i < 7; i++) await Api.NewToolAsync();
        var first = await Api.Get("/tools");
        Assert.Equal(20, first.Items.Length);
        Assert.Single((await Api.Get($"/tools?cursor={first.NextCursor}")).Items);
    }

    [Fact]
    public async Task PAGE_1_exact_page_boundary_gives_null_cursor()
    {
        for (var i = 0; i < 4; i++) await Api.NewToolAsync();
        var p1 = await Api.Get("/tools?limit=2");
        Assert.NotNull(p1.NextCursor);
        var p2 = await Api.Get($"/tools?limit=2&cursor={p1.NextCursor}");
        Assert.Equal(2, p2.Items.Length);
        Assert.Null(p2.NextCursor);
        var all = await Api.Get("/tools?limit=4");
        Assert.Null(all.NextCursor);
        // default limit 20
        for (var i = 0; i < 20; i++) await Api.NewToolAsync();
        var d = await Api.Get("/tools");
        Assert.Equal(20, d.Items.Length);
        Assert.NotNull(d.NextCursor);
        // Cursor reuse many times, different limit.
        Assert.Equal(Ids(await Api.Get($"/tools?cursor={d.NextCursor}")), Ids(await Api.Get($"/tools?cursor={d.NextCursor}")));
        Assert.Equal(4, (await Api.Get($"/tools?cursor={d.NextCursor}&limit=50")).Items.Length);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task PAGE_1_limit_rules(string limit)
    {
        Assert.Equal(["limit"], (await Api.Get("/members?limit=" + limit)).ErrorKeys);
    }

    [Fact]
    public async Task PAGE_2_renaming_a_long_named_anchor_skips_nothing_ascending()
    {
        var x = await Api.NewToolAsync(new { name = "b" });
        var y = await Api.NewToolAsync(new { name = "c" });
        var seen = await WalkAfterRenamingAnchorAsync("name", "!" + LongestName[2..], renameTo: "zz");
        Assert.Equal(1, seen.Count(id => id == x.Id));
        Assert.Equal(1, seen.Count(id => id == y.Id));
    }

    [Fact]
    public async Task PAGE_2_renaming_a_long_named_anchor_skips_nothing_descending()
    {
        var x = await Api.NewToolAsync(new { name = "b" });
        var y = await Api.NewToolAsync(new { name = "c" });
        var seen = await WalkAfterRenamingAnchorAsync("-name", LongestName, renameTo: "a");
        Assert.Equal(1, seen.Count(id => id == x.Id));
        Assert.Equal(1, seen.Count(id => id == y.Id));
    }

    // Members paging with createdAt ties (same second) and concurrent insert.
    [Fact]
    public async Task PAGE_2_members_ties_and_inserts()
    {
        var ids = new List<string>();
        for (var i = 0; i < 7; i++) ids.Add((await Api.NewMemberAsync()).Id);
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var page = await Api.Get("/members?limit=2&q=user" + (cursor is null ? "" : "&cursor=" + cursor));
            Assert.Equal(200, page.Status);
            seen.AddRange(Ids(page));
            cursor = page.NextCursor;
            await Api.NewMemberAsync();
        } while (cursor is not null);
        Assert.All(ids, id => Assert.Single(seen, s => s == id));
        Assert.Equal(seen.Distinct().Count(), seen.Count);
    }

    [Fact]
    public async Task PAGE_2_cursor_still_works_after_a_restart()
    {
        foreach (var name in new[] { "alpha", "beta", "gamma" }) await Api.NewToolAsync(new { name });
        var first = await Api.Get("/tools?limit=1");
        var cursor = first.Json.GetProperty("nextCursor").GetString();
        await Fixture.RestartAsync();
        var second = await Api.Get($"/tools?limit=1&cursor={cursor}");
        Assert.Equal(200, second.Status);
        Assert.Equal("beta", second.Json.GetProperty("items")[0].GetProperty("name").GetString());
    }

    // PAGE-3: cross-endpoint cursors, sort/filter equivalences.
    [Fact]
    public async Task PAGE_3_cross_endpoint_cursors_and_equivalences()
    {
        var m = await Api.NewMemberAsync();
        for (var i = 0; i < 3; i++)
        {
            var t = await Api.NewToolAsync();
            await Api.ReserveOk(t.Id, "2026-03-05", "2026-03-06", memberId: m.Id);
            var t2 = await Api.NewToolAsync();
            await Api.WalkInOk(t2.Id, (await Api.NewMemberAsync()).Id, "2026-03-05");
        }
        var res = await Api.Get("/reservations?limit=1&status=reserved&status=cancelled");
        Assert.NotNull(res.NextCursor);
        Assert.Equal(200, (await Api.Get($"/reservations?status=cancelled&status=reserved&status=reserved&cursor={res.NextCursor}")).Status);
        Assert.Equal("invalid-cursor", (await Api.Get($"/reservations?status=reserved&cursor={res.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/loans?cursor={res.NextCursor}")).ProblemType);
        var loans = await Api.Get("/loans?limit=1");
        Assert.Equal("invalid-cursor", (await Api.Get($"/reservations?cursor={loans.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/members?cursor={loans.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?cursor={loans.NextCursor}")).ProblemType);
        // tools: sort=-name cursor not usable with sort=name; maxDailyFeeCents=-0 vs 0
        var byFee = await Api.Get("/tools?maxDailyFeeCents=-0&limit=1&includeRetired=true");
        Assert.Equal(200, byFee.Status);
        var tools = await Api.Get("/tools?limit=1&sort=-name");
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?cursor={tools.NextCursor}")).ProblemType);
        Assert.Equal(200, (await Api.Get($"/tools?sort=-name&cursor={tools.NextCursor}")).Status);
        var byCat = await Api.Get("/tools?limit=1&category=power-tools");
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?cursor={byCat.NextCursor}")).ProblemType);
        // availability filter dates
        var av = await Api.Get("/tools?limit=1&availableFrom=2026-04-01&availableTo=2026-04-02");
        Assert.Equal(200, (await Api.Get($"/tools?availableFrom=2026-04-01&availableTo=2026-04-02&cursor={av.NextCursor}")).Status);
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?availableFrom=2026-04-01&availableTo=2026-04-03&cursor={av.NextCursor}")).ProblemType);
    }

    // Cursor with characters outside the ID set / base64 variants must give invalid-cursor, not validation or 500.
    [Fact]
    public async Task PAGE_3_cursor_character_variants_are_invalid()
    {
        for (var i = 0; i < 3; i++) await Api.NewToolAsync();
        var c = (await Api.Get("/tools?limit=1")).NextCursor!;
        foreach (var variant in new[]
                 {
                     c + "=", c + "==", c.Replace('-', '+').Replace('_', '/'), c[..10] + " " + c[10..], c[..10] + "%0A" + c[10..],
                     c[..10] + "~" + c[11..], c[..10] + "." + c[11..], c[..10] + c[10..].ToUpperInvariant(),
                     c[..10] + "é" + c[11..],
                 })
        {
            var r = await Api.Get("/tools?cursor=" + (variant.Contains("%0A") ? variant : Uri.EscapeDataString(variant)));
            if (variant == c) continue;
            Assert.True(r.ProblemType == "invalid-cursor", $"{variant}: {r}");
        }
        // adding a character in the middle
        foreach (var ch in "AaZz09-_.~")
        {
            var r = await Api.Get("/tools?cursor=" + Uri.EscapeDataString(c[..12] + ch + c[12..]));
            Assert.True(r.ProblemType == "invalid-cursor", $"add {ch}: {r}");
        }
        // changing each middle character
        for (var i = 1; i < c.Length - 1; i++)
        {
            var ch = c[i] == 'A' ? 'B' : 'A';
            var r = await Api.Get("/tools?cursor=" + c[..i] + ch + c[(i + 1)..]);
            Assert.True(r.ProblemType == "invalid-cursor", $"change {i}: {r}");
            var r2 = await Api.Get("/tools?cursor=" + c[..i] + c[(i + 1)..]);
            Assert.True(r2.ProblemType == "invalid-cursor", $"remove {i}: {r2}");
        }
    }

    [Fact]
    public async Task PAGE_3_cursor_with_other_filter_invalid()
    {
        for (var i = 0; i < 3; i++) await Api.NewMemberAsync("staff");
        var first = await Api.Get("/members?role=staff&limit=1");
        var cursor = first.NextCursor!;
        Assert.Equal("invalid-cursor", (await Api.Get($"/members?role=admin&cursor={cursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/members?cursor={cursor}")).ProblemType);
        Assert.Equal(200, (await Api.Get($"/members?role=staff&limit=5&cursor={cursor}")).Status);
        Assert.Equal(200, (await Api.Get($"/members?role=staff&role=staff&q=&cursor={cursor}")).Status);
    }

    [Fact]
    public async Task PAGE_3_repeated_cursor_is_validation_and_garbage_is_invalid_cursor()
    {
        var r = await Api.Get("/members?cursor=aaaaaaaaaaaaaaaaaaaa&cursor=aaaaaaaaaaaaaaaaaaaa");
        Assert.Equal("validation", r.ProblemType);
        Assert.Equal(["cursor"], r.ErrorKeys);
        Assert.Equal("invalid-cursor", (await Api.Get("/members?cursor=aaaaaaaaaaaaaaaaaaaa")).ProblemType);
        Assert.Equal(200, (await Api.Get("/members?cursor=")).Status);
    }

    [Fact]
    public async Task PAGE_3_equivalences()
    {
        for (var i = 0; i < 3; i++) await Api.NewToolAsync(new { tags = new[] { "a", "b" }, dailyFeeCents = 5 });
        var byName = await Api.Get("/tools?sort=name&limit=1");
        Assert.Equal(200, (await Api.Get($"/tools?limit=1&cursor={byName.NextCursor}")).Status);
        var byFee = await Api.Get("/tools?maxDailyFeeCents=05&limit=1");
        Assert.Equal(200, (await Api.Get($"/tools?maxDailyFeeCents=5&cursor={byFee.NextCursor}")).Status);
        var byTag = await Api.Get("/tools?tag=a&tag=b&limit=1");
        Assert.Equal(200, (await Api.Get($"/tools?tag=b&tag=a&tag=a&cursor={byTag.NextCursor}")).Status);
        Assert.Equal(200, (await Api.Get($"/tools?tag=a&tag=b&q=&includeRetired=false&cursor={byTag.NextCursor}")).Status);
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?tag=a&cursor={byTag.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?tag=a&tag=b&sort=-name&cursor={byTag.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?tag=a&tag=b&includeRetired=true&cursor={byTag.NextCursor}")).ProblemType);
    }

    [Fact]
    public async Task PAGE_3_tampered_cursor_invalid()
    {
        for (var i = 0; i < 3; i++) await Api.NewToolAsync();
        var cursor = (await Api.Get("/tools?limit=1")).NextCursor!;
        var mid = cursor.Length / 2;
        var tampered = cursor[..mid] + (cursor[mid] == 'A' ? 'B' : 'A') + cursor[(mid + 1)..];
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?cursor={tampered}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?cursor={cursor[..mid]}{cursor[(mid + 1)..]}")).ProblemType);
        for (var i = 0; i < 3; i++) await Api.NewMemberAsync();
        var memberCursor = (await Api.Get("/members?limit=1")).NextCursor!;
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?cursor={memberCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get("/tools?cursor=" + Uri.EscapeDataString("abc$def/ghijklmnopq"))).ProblemType);
    }

    // PAGE-3: every role value is a different filter from no role; status filters and q differ from none; on tools,
    // all condition values, a huge maxDailyFeeCents or another sort are different filters, while defaults and unknowns are not.
    [Fact]
    public async Task PAGE_3_every_value_of_a_filter_is_not_the_same_as_no_filter()
    {
        for (var i = 0; i < 3; i++) await Api.NewMemberAsync();
        var all = await Api.Get("/members?role=member&role=staff&role=admin&limit=1");
        Assert.NotNull(all.NextCursor);
        Assert.Equal("invalid-cursor", (await Api.Get($"/members?cursor={all.NextCursor}")).ProblemType);
        Assert.Equal(200, (await Api.Get($"/members?role=admin&role=staff&role=member&role=admin&cursor={all.NextCursor}")).Status);
        var active = await Api.Get("/members?status=active&limit=1");
        Assert.Equal("invalid-cursor", (await Api.Get($"/members?cursor={active.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/members?status=active&status=suspended&cursor={active.NextCursor}")).ProblemType);
        var none = await Api.Get("/members?limit=1");
        Assert.Equal("invalid-cursor", (await Api.Get($"/members?status=active&cursor={none.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/members?q=user&cursor={none.NextCursor}")).ProblemType);
        for (var i = 0; i < 3; i++) await Api.NewToolAsync();
        var t = await Api.Get("/tools?limit=1");
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?condition=new&condition=good&condition=worn&condition=broken&cursor={t.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?maxDailyFeeCents=9007199254740991&cursor={t.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/tools?sort=dailyFeeCents&cursor={t.NextCursor}")).ProblemType);
        Assert.Equal(200, (await Api.Get($"/tools?includeRetired=false&sort=name&q=&unknown=5&limit=7&cursor={t.NextCursor}")).Status);
    }

    // PAGE-3: on reservations, memberId filters differ from each other and from none; for a member-role caller,
    // filtering on their own id is still a different filter from none.
    [Fact]
    public async Task PAGE_3_reservation_member_filters_and_a_members_own_id_differ_from_no_filter()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        for (var i = 0; i < 3; i++)
        {
            await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-05", "2026-03-06", memberId: m.Id);
            await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-05", "2026-03-06", memberId: other.Id);
        }
        var byM = await Api.Get($"/reservations?memberId={m.Id}&limit=1");
        Assert.Equal(200, (await Api.Get($"/reservations?memberId={m.Id}&cursor={byM.NextCursor}")).Status);
        Assert.Equal("invalid-cursor", (await Api.Get($"/reservations?memberId={other.Id}&cursor={byM.NextCursor}")).ProblemType);
        Assert.Equal("invalid-cursor", (await Api.Get($"/reservations?cursor={byM.NextCursor}")).ProblemType);
        var own = await Api.Get("/reservations?limit=1", key: m.Key);
        Assert.Equal(6, (await Api.Walk("/reservations", 1)).Count);
        Assert.Equal("invalid-cursor", (await Api.Get($"/reservations?memberId={m.Id}&cursor={own.NextCursor}", key: m.Key)).ProblemType);
        Assert.Equal(200, (await Api.Get($"/reservations?cursor={own.NextCursor}", key: m.Key)).Status);
    }

    // PAGE-1: cursor shape (16-512 ID characters), reuse gives the same page, limit=1 and the default limit.
    [Fact]
    public async Task PAGE_1_cursor_shape_reuse_and_limit_one()
    {
        for (var i = 0; i < 5; i++) await Api.NewMemberAsync();
        for (var i = 0; i < 5; i++) await Api.NewToolAsync(new { name = new string('x', 99) + i });
        foreach (var path in new[] { "/members?limit=1", "/tools?limit=1", "/tools?limit=1&sort=-name&q=xxx", "/tools?limit=2&sort=createdAt" })
        {
            var r = await Api.Get(path);
            Assert.Matches("^[A-Za-z0-9._~-]{16,512}$", r.NextCursor!);
            var a = await Api.Get(path + "&cursor=" + r.NextCursor);
            var b = await Api.Get(path + "&cursor=" + r.NextCursor);
            Assert.Equal(Ids(a), Ids(b));
            Assert.Equal(a.NextCursor is null, b.NextCursor is null);
        }
        var one = await Api.Get("/members?limit=1");
        Assert.Single(one.Items);
        Assert.Equal(6, (await Api.Get("/members")).Items.Length);
        Assert.Null((await Api.Get("/members")).NextCursor);
    }

    // PAGE-1: limit=100 returns 100 items of 101, the next page the last one with a null cursor; the default is 20.
    [Fact]
    public async Task PAGE_1_limit_100_boundary()
    {
        var items = Enumerable.Range(0, 101).Select(i => new { assetTag = $"LIM-{i:D4}", name = "n", category = "garden", dailyFeeCents = 0, depositCents = 0 }).ToArray();
        Assert.Equal(201, (await Api.Post("/tools/import", new { tools = items })).Status);
        var p1 = await Api.Get("/tools?limit=100");
        Assert.Equal(100, p1.Items.Length);
        Assert.NotNull(p1.NextCursor);
        var p2 = await Api.Get($"/tools?limit=100&cursor={p1.NextCursor}");
        Assert.Single(p2.Items);
        Assert.Null(p2.NextCursor);
        var d = await Api.Get("/tools");
        Assert.Equal(20, d.Items.Length);
    }

    // PAGE-3: values are compared by parsed meaning, so maxDailyFeeCents -0, 0 and 000 are the same filter.
    [Fact]
    public async Task PAGE_3_minus_zero_and_leading_zeros_are_the_same_max_fee()
    {
        for (var i = 0; i < 3; i++) await Api.NewToolAsync(new { dailyFeeCents = 0 });
        var c = await Api.Get("/tools?maxDailyFeeCents=-0&limit=1");
        Assert.Equal(200, (await Api.Get($"/tools?maxDailyFeeCents=0&cursor={c.NextCursor}")).Status);
        Assert.Equal(200, (await Api.Get($"/tools?maxDailyFeeCents=000&limit=50&cursor={c.NextCursor}")).Status);
    }

    // PAGE-1: nextCursor is null when a filtered list's last page is exactly full, even though items that don't match
    // the filter follow in the endpoint's order.
    [Fact]
    public async Task PAGE_1_filtered_last_page_exactly_full_gives_null_cursor()
    {
        var other = await Api.NewMemberAsync();
        for (var i = 0; i < 2; i++) await Api.WalkInOk((await Api.NewToolAsync()).Id, other.Id, "2026-03-05");
        await Api.SetClockAsync("2026-03-02T10:00:00Z"); // later checkouts sort first (checkoutDate descending)
        var m = await Api.NewMemberAsync();
        var mine = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var loan = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-05");
            mine.Add(loan);
            if (i < 2) Assert.Equal(200, (await Api.Return(loan)).Status); // stay under the active-item limit
        }
        Assert.NotNull((await Api.Get("/loans?limit=4")).NextCursor); // the other member's loans follow

        var p1 = await Api.Get($"/loans?memberId={m.Id}&limit=2");
        Assert.Equal(2, p1.Items.Length);
        Assert.NotNull(p1.NextCursor);
        var p2 = await Api.Get($"/loans?memberId={m.Id}&limit=2&cursor={p1.NextCursor}");
        Assert.Equal(200, p2.Status);
        Assert.Equal(2, p2.Items.Length);
        Assert.Null(p2.NextCursor);
        Assert.Equal(mine.Order(StringComparer.Ordinal), Ids(p1).Concat(Ids(p2)));

        var whole = await Api.Get($"/loans?memberId={m.Id}&limit=4");
        Assert.Equal(4, whole.Items.Length);
        Assert.Null(whole.NextCursor);
    }
}
