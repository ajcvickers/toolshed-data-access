using System.Text.Json;
using Toolshed.Tests.Support;

namespace Toolshed.Tests;

public class ToolSearchTests(ApiFixture fixture) : ApiTest(fixture)
{
    private static string[] Ids(Resp r) => r.Items.Select(i => i.GetProperty("id").GetString()!).ToArray();
    private static string[] Names(Resp r) => r.Items.Select(i => i.GetProperty("name").GetString()!).ToArray();

    [Fact]
    public async Task TOOL_7_default_sort_name_case_insensitive_then_id()
    {
        var b = await Api.NewToolAsync(new { name = "b" });
        var upper = await Api.NewToolAsync(new { name = "A" });
        var lower = await Api.NewToolAsync(new { name = "a" });
        var r = await Api.Get("/tools");
        Assert.Equal(200, r.Status);
        var ties = new[] { upper.Id, lower.Id }.Order(StringComparer.Ordinal);
        Assert.Equal((string[])[.. ties, b.Id], Ids(r));
        Assert.Equal(Ids(r), Ids(await Api.Get("/tools?sort=name")));
    }

    [Fact]
    public async Task TOOL_7_name_sort_is_by_code_point_not_locale()
    {
        // en_US collation would put "a b" after "ab" and ignore case/punctuation differently.
        foreach (var name in new[] { "ab", "a b", "a-c", "Zed", "éclair", "_x" }) await Api.NewToolAsync(new { name });
        var expected = new[] { "ab", "a b", "a-c", "Zed", "éclair", "_x" }.OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal);
        Assert.Equal(expected, Names(await Api.Get("/tools")));
    }

    [Fact]
    public async Task TOOL_7_sorts()
    {
        var cheap = await Api.NewToolAsync(new { name = "c", dailyFeeCents = 100 });
        await Api.SetClockAsync("2026-03-01T10:00:05Z");
        var pricey = await Api.NewToolAsync(new { name = "a", dailyFeeCents = 900 });
        await Api.SetClockAsync("2026-03-01T10:00:10Z");
        var mid1 = await Api.NewToolAsync(new { name = "b", dailyFeeCents = 500 });
        var mid2 = await Api.NewToolAsync(new { name = "d", dailyFeeCents = 500 });
        var mids = new[] { mid1.Id, mid2.Id }.Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["d", "c", "b", "a"], Names(await Api.Get("/tools?sort=-name")));
        Assert.Equal((string[])[cheap.Id, .. mids, pricey.Id], Ids(await Api.Get("/tools?sort=dailyFeeCents")));
        Assert.Equal((string[])[pricey.Id, .. mids, cheap.Id], Ids(await Api.Get("/tools?sort=-dailyFeeCents")));
        Assert.Equal((string[])[cheap.Id, pricey.Id, .. mids], Ids(await Api.Get("/tools?sort=createdAt")));
        Assert.Equal((string[])[.. mids, pricey.Id, cheap.Id], Ids(await Api.Get("/tools?sort=-createdAt")));
    }

    [Fact]
    public async Task TOOL_7_q_is_literal()
    {
        var names = new[] { "100% oak", "a_b", "back\\slash", "it's", "star*" };
        var ids = new Dictionary<string, string>();
        foreach (var name in names) ids[name] = (await Api.NewToolAsync(new { name })).Id;
        await Api.NewToolAsync(new { name = "plain" });
        Assert.Equal([ids["100% oak"]], Ids(await Api.Get("/tools?q=%25")));
        Assert.Equal([ids["a_b"]], Ids(await Api.Get("/tools?q=_")));
        Assert.Equal([ids["back\\slash"]], Ids(await Api.Get("/tools?q=%5C")));
        Assert.Equal([ids["it's"]], Ids(await Api.Get("/tools?q=%27")));
        Assert.Equal([ids["star*"]], Ids(await Api.Get("/tools?q=%2A")));
        Assert.Single((await Api.Get("/tools?q=%20oak")).Items);
        Assert.Empty((await Api.Get("/tools?q=%20%20oak")).Items);
    }

    [Fact]
    public async Task TOOL_7_q_unicode_case_insensitive()
    {
        var a = await Api.NewToolAsync(new { name = "ÉCLAIR sander" });
        var b = await Api.NewToolAsync(new { name = "Plain", description = "Comes with a CASE" });
        await Api.NewToolAsync(new { name = "Other" });
        Assert.Equal([a.Id], Ids(await Api.Get("/tools?q=" + Uri.EscapeDataString("éclair"))));
        Assert.Equal([b.Id], Ids(await Api.Get("/tools?q=case")));
        Assert.Equal(3, (await Api.Get("/tools?q=")).Items.Length);
    }

    [Fact]
    public async Task TOOL_7_tag_all_condition_any()
    {
        var ab = await Api.NewToolAsync(new { tags = new[] { "a", "b" }, condition = "worn" });
        var a = await Api.NewToolAsync(new { tags = new[] { "a" }, condition = "new" });
        await Api.NewToolAsync(new { tags = new[] { "b" }, condition = "good" });
        Assert.Equal([ab.Id], Ids(await Api.Get("/tools?tag=a&tag=b")));
        Assert.Equal(new[] { ab.Id, a.Id }.Order(), Ids(await Api.Get("/tools?tag=a&sort=createdAt")).Order());
        Assert.Equal(new[] { ab.Id, a.Id }.Order(), Ids(await Api.Get("/tools?condition=worn&condition=new")).Order());
    }

    [Fact]
    public async Task TOOL_7_max_fee_and_category()
    {
        var cheap = await Api.NewToolAsync(new { dailyFeeCents = 100, category = "garden" });
        var exact = await Api.NewToolAsync(new { dailyFeeCents = 200, category = "garden" });
        await Api.NewToolAsync(new { dailyFeeCents = 201, category = "garden" });
        await Api.NewToolAsync(new { dailyFeeCents = 100, category = "ladders" });
        Assert.Equal(new[] { cheap.Id, exact.Id }.Order(), Ids(await Api.Get("/tools?category=garden&maxDailyFeeCents=200")).Order());
        Assert.Equal(new[] { cheap.Id, exact.Id }.Order(), Ids(await Api.Get("/tools?category=garden&maxDailyFeeCents=0200")).Order());
    }

    [Fact]
    public async Task TOOL_7_available_filter()
    {
        var reserved = await Api.NewToolAsync();
        await Api.ReserveOk(reserved.Id, "2026-03-10", "2026-03-13");
        var broken = await Api.NewToolAsync(new { condition = "broken" });
        var retired = await Api.NewToolAsync();
        await Api.Delete($"/tools/{retired.Id}", ifMatch: retired.ETag);
        var free = await Api.NewToolAsync();
        var onLoan = await Api.NewToolAsync();
        await Api.WalkInOk(onLoan.Id, (await Api.NewMemberAsync()).Id, "2026-03-11");

        Assert.Equal([free.Id], Ids(await Api.Get("/tools?availableFrom=2026-03-10&availableTo=2026-03-12")));
        Assert.Equal(new[] { free.Id, reserved.Id, onLoan.Id }.Order(),
            Ids(await Api.Get("/tools?availableFrom=2026-03-13&availableTo=2026-03-14")).Order());
        // Half-open: the reservation starting 03-10 does not overlap [03-08, 03-10); the loan does. Retired tools never match.
        Assert.Equal(new[] { free.Id, reserved.Id }.Order(),
            Ids(await Api.Get("/tools?availableFrom=2026-03-08&availableTo=2026-03-10&includeRetired=true")).Order());
    }

    [Fact]
    public async Task TOOL_7_available_range_has_no_length_or_date_limit()
    {
        // v0.9 C-5: only TOOL-7's rules apply; TOOL-8's 1–90 day limit is for /tools/{id}/availability alone.
        var reserved = await Api.NewToolAsync();
        await Api.ReserveOk(reserved.Id, "2026-03-10", "2026-03-13");
        var free = await Api.NewToolAsync();

        var year = await Api.Get("/tools?availableFrom=2026-03-01&availableTo=2027-06-01"); // 457 days
        Assert.Equal(200, year.Status);
        Assert.Equal([free.Id], Ids(year));
        var past = await Api.Get("/tools?availableFrom=2020-01-01&availableTo=2020-01-02");
        Assert.Equal(200, past.Status);
        Assert.Equal(new[] { free.Id, reserved.Id }.Order(), Ids(past).Order());
    }

    [Fact]
    public async Task TOOL_7_available_pair_keys()
    {
        Assert.Equal(["availableTo"], (await Api.Get("/tools?availableFrom=2026-03-10")).ErrorKeys);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableTo=2026-03-10")).ErrorKeys);
        Assert.Equal(["availableTo"], (await Api.Get("/tools?availableFrom=2026-03-10&availableTo=2026-03-10")).ErrorKeys);
        Assert.Equal(["availableFrom", "availableTo"], (await Api.Get("/tools?availableFrom=bad")).ErrorKeys);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=bad&availableTo=2026-03-10")).ErrorKeys);
    }

    [Fact]
    public async Task TOOL_7_include_retired()
    {
        var retired = await Api.NewToolAsync();
        await Api.Delete($"/tools/{retired.Id}", ifMatch: retired.ETag);
        var live = await Api.NewToolAsync();
        Assert.Equal([live.Id], Ids(await Api.Get("/tools")));
        Assert.Equal([live.Id], Ids(await Api.Get("/tools?includeRetired=false")));
        Assert.Equal(2, (await Api.Get("/tools?includeRetired=true")).Items.Length);

        var m = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Get("/tools?includeRetired=true", key: m.Key)).ProblemType);
        Assert.Equal("forbidden", (await Api.Get("/tools?includeRetired=false&includeRetired=true", key: m.Key)).ProblemType);
        Assert.Equal(200, (await Api.Get("/tools?includeRetired=false", key: m.Key)).Status);
        Assert.Equal(["includeRetired"], (await Api.Get("/tools?includeRetired=false&includeRetired=false", key: m.Key)).ErrorKeys);
    }

    [Fact]
    public async Task TOOL_7_invalid_values_keyed()
    {
        var r = await Api.Get("/tools?category=x&tag=BAD&condition=x&maxDailyFeeCents=-1&sort=x&includeRetired=yes&limit=0");
        Assert.Equal(["category", "condition", "includeRetired", "limit", "maxDailyFeeCents", "sort", "tag"], r.ErrorKeys);
        Assert.Equal(["category"], (await Api.Get("/tools?category=garden&category=garden")).ErrorKeys);
        Assert.Equal(["maxDailyFeeCents"], (await Api.Get("/tools?maxDailyFeeCents=9007199254740992")).ErrorKeys);
        Assert.Equal(["sort"], (await Api.Get("/tools?sort=")).ErrorKeys);
    }

    [Fact]
    public async Task TOOL_7_pagination_stable_under_insert()
    {
        var originals = new List<string>();
        for (var i = 0; i < 5; i++) originals.Add((await Api.NewToolAsync(new { name = $"tool {i}" })).Id);
        var seen = new List<string>();
        string? cursor = null;
        var inserted = 0;
        do
        {
            var page = await Api.Get("/tools?limit=2" + (cursor is null ? "" : "&cursor=" + cursor));
            Assert.Equal(200, page.Status);
            seen.AddRange(Ids(page));
            cursor = page.NextCursor;
            await Api.NewToolAsync(new { name = $"inserted {inserted++}" });
        } while (cursor is not null);
        Assert.All(originals, id => Assert.Single(seen, s => s == id));
        Assert.Equal(seen.Distinct().Count(), seen.Count);
    }

    [Fact]
    public async Task TOOL_7_pagination_each_sort()
    {
        for (var i = 0; i < 5; i++) await Api.NewToolAsync(new { name = $"t{i % 2}", dailyFeeCents = 100 * (i % 3) });
        foreach (var sort in new[] { "name", "-name", "dailyFeeCents", "-dailyFeeCents", "createdAt", "-createdAt" })
        {
            var all = Ids(await Api.Get($"/tools?sort={sort}&limit=100"));
            var walked = new List<string>();
            string? cursor = null;
            do
            {
                var page = await Api.Get($"/tools?sort={sort}&limit=2" + (cursor is null ? "" : "&cursor=" + cursor));
                walked.AddRange(Ids(page));
                cursor = page.NextCursor;
            } while (cursor is not null);
            Assert.Equal(all, walked);
        }
    }

    [Fact]
    public async Task TOOL_7_pagination_with_long_unicode_names()
    {
        for (var i = 0; i < 3; i++) await Api.NewToolAsync(new { name = string.Concat(Enumerable.Repeat("\U0001F600", 99)) + i });
        var first = await Api.Get("/tools?limit=1");
        Assert.InRange(first.NextCursor!.Length, 16, 512);
        var second = await Api.Get($"/tools?limit=1&cursor={first.NextCursor}");
        Assert.Equal(200, second.Status);
        Assert.NotEqual(Ids(first), Ids(second));
    }

    // GEN-10: simple lower-case mapping of supplementary characters; ordering by code point (not UTF-16).
    [Fact]
    public async Task TOOL_7_unicode_sort_keys()
    {
        // Deseret capital long I (U+10400) lowercases to U+10428.
        var dUpperB = await Api.NewToolAsync(new { name = "\U00010400b" });
        var dLowerA = await Api.NewToolAsync(new { name = "\U00010428a" });
        var priv = await Api.NewToolAsync(new { name = "" });
        var full = await Api.NewToolAsync(new { name = "ａ" });
        var cher = await Api.NewToolAsync(new { name = "Ꭰz" }); // Cherokee A -> U+AB70
        var georg = await Api.NewToolAsync(new { name = "Ა" }); // Georgian Mtavruli -> U+10D0
        // Expected code point order of lowered keys: U+10D0, U+AB70 z, U+E000, U+FF41, U+10428 a, U+10428 b
        string[] expected = [georg.Id, cher.Id, priv.Id, full.Id, dLowerA.Id, dUpperB.Id];
        var all = await Api.Get("/tools?limit=100");
        Assert.Equal(expected, Ids(all));
        Assert.Equal(expected, (await Api.Walk("/tools", 1)).ToArray());
        Assert.Equal(expected.Reverse(), (await Api.Walk("/tools?sort=-name", 1)).ToArray());
        Assert.Equal(2, (await Api.Get("/tools?q=" + Uri.EscapeDataString("\U00010428"))).Items.Length);
        Assert.Single((await Api.Get("/tools?q=" + Uri.EscapeDataString("ꭰ"))).Items);
        Assert.Single((await Api.Get("/tools?q=" + Uri.EscapeDataString("ა"))).Items);
    }

    // TOOL-7: tag filter must contain all tags, invalid tag keyed, empty tag value invalid.
    [Fact]
    public async Task TOOL_7_tool_filter_edges()
    {
        Assert.Equal(["tag"], (await Api.Get("/tools?tag=")).ErrorKeys);
        Assert.Equal(["condition"], (await Api.Get("/tools?condition=")).ErrorKeys);
        Assert.Equal(["condition"], (await Api.Get("/tools?condition=good&condition=Good")).ErrorKeys);
        Assert.Equal(["category"], (await Api.Get("/tools?category=")).ErrorKeys);
        Assert.Equal(["maxDailyFeeCents"], (await Api.Get("/tools?maxDailyFeeCents=")).ErrorKeys);
        Assert.Equal(["includeRetired"], (await Api.Get("/tools?includeRetired=")).ErrorKeys);
        Assert.Equal(["q"], (await Api.Get("/tools?q=&q=x")).ErrorKeys);
        Assert.Equal(["sort"], (await Api.Get("/tools?sort=name&sort=name")).ErrorKeys);
        Assert.Equal(["tag"], (await Api.Get("/tools?tag=" + new string('a', 31))).ErrorKeys);
        Assert.Equal(200, (await Api.Get("/tools?tag=" + new string('a', 30))).Status);
        Assert.Equal(200, (await Api.Get("/tools?maxDailyFeeCents=9007199254740991")).Status);
        var m = await Api.NewMemberAsync();
        Assert.Equal(["includeRetired"], (await Api.Get("/tools?includeRetired=TRUE", key: m.Key)).ErrorKeys);
        Assert.Equal("forbidden", (await Api.Get("/tools?includeRetired=true&limit=0", key: m.Key)).ProblemType);
        // q matches description, and whitespace is not trimmed
        var d = await Api.NewToolAsync(new { name = "zzz", description = "Has  Two Spaces" });
        Assert.Equal([d.Id], Ids(await Api.Get("/tools?q=" + Uri.EscapeDataString("s  t"))));
        Assert.Empty((await Api.Get("/tools?q=" + Uri.EscapeDataString(" zzz"))).Items);
    }

    [Fact]
    public async Task TOOL_8_availability()
    {
        var t = await Api.NewToolAsync();
        await Api.ReserveOk(t.Id, "2026-03-10", "2026-03-13");
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-04");
        var m = await Api.NewMemberAsync();
        var r = await Api.Get($"/tools/{t.Id}/availability?from=2026-03-01&to=2026-03-31", key: m.Key);
        Assert.Equal(200, r.Status);
        var busy = r.Json.GetProperty("busy").EnumerateArray()
            .Select(b => (b.GetProperty("from").GetString(), b.GetProperty("to").GetString(), b.GetProperty("kind").GetString())).ToArray();
        Assert.Equal([("2026-03-01", "2026-03-04", "loan"), ("2026-03-10", "2026-03-13", "reservation")], busy);
    }

    [Fact]
    public async Task TOOL_8_overdue_loan_extends_to_tomorrow_and_sort_ties()
    {
        var t = await Api.NewToolAsync();
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        await Api.SetClockAsync("2026-03-05T10:00:00Z");
        await Api.ReserveOk(t.Id, "2026-03-06", "2026-03-08");
        var r = await Api.Get($"/tools/{t.Id}/availability?from=2026-03-01&to=2026-03-10");
        var busy = r.Json.GetProperty("busy").EnumerateArray()
            .Select(b => (b.GetProperty("from").GetString(), b.GetProperty("to").GetString(), b.GetProperty("kind").GetString())).ToArray();
        Assert.Equal([("2026-03-01", "2026-03-06", "loan"), ("2026-03-06", "2026-03-08", "reservation")], busy);
    }

    [Fact]
    public async Task TOOL_8_clipped_and_range_rules()
    {
        var t = await Api.NewToolAsync();
        await Api.ReserveOk(t.Id, "2026-03-10", "2026-03-13");
        await Api.Patch($"/tools/{t.Id}", new { condition = "broken" }, ifMatch: t.ETag);
        var r = await Api.Get($"/tools/{t.Id}/availability?from=2026-03-11&to=2026-03-12");
        Assert.Equal("2026-03-11", r.Json.GetProperty("busy")[0].GetProperty("from").GetString());
        Assert.Equal("2026-03-12", r.Json.GetProperty("busy")[0].GetProperty("to").GetString());
        Assert.Equal(0, (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-13&to=2026-03-14")).Json.GetProperty("busy").GetArrayLength());
        Assert.Equal(["to"], (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-10&to=2026-03-10")).ErrorKeys);
        Assert.Equal(["to"], (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-01&to=2026-05-31")).ErrorKeys);
        Assert.Equal(200, (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-01&to=2026-05-30")).Status);
        Assert.Equal(["from", "to"], (await Api.Get($"/tools/{t.Id}/availability")).ErrorKeys);
        Assert.Equal(["from"], (await Api.Get($"/tools/{t.Id}/availability?from=x&to=2026-03-01")).ErrorKeys);
    }

    [Fact]
    public async Task TOOL_8_unknown_tool_404()
    {
        Assert.Equal("not-found", (await Api.Get("/tools/nope/availability?from=2026-03-01&to=2026-03-02")).ProblemType);
    }

    // TOOL-7 / GEN-16: a percent-encoded + in q is a literal plus.
    [Fact]
    public async Task TOOL_7_q_percent_encoded_plus_is_literal()
    {
        var cpp = await Api.NewToolAsync(new { name = "C++ wrench" });
        await Api.NewToolAsync(new { name = "C wrench" });
        Assert.Equal([cpp.Id], Ids(await Api.Get("/tools?q=%2B%2B")));
        Assert.Equal([cpp.Id], Ids(await Api.Get("/tools?q=c%2B")));
    }

    // TOOL-7: ties are broken by id ascending for descending sorts too, on single pages and walks.
    [Fact]
    public async Task TOOL_7_descending_sorts_break_ties_by_id_ascending()
    {
        var ids = new List<string>();
        await Api.SetClockAsync("2026-03-01T10:00:10Z");
        for (var i = 0; i < 4; i++) ids.Add((await Api.NewToolAsync(new { name = i % 2 == 0 ? "same" : "SAME", dailyFeeCents = 7 })).Id);
        await Api.SetClockAsync("2026-03-01T10:00:30Z");
        var later = await Api.NewToolAsync(new { name = "aaa", dailyFeeCents = 1 });
        var asc = ids.Order(StringComparer.Ordinal).ToArray();
        Assert.Equal((string[])[.. asc, later.Id], Ids(await Api.Get("/tools?sort=-name")));
        Assert.Equal((string[])[later.Id, .. asc], Ids(await Api.Get("/tools?sort=-createdAt")));
        Assert.Equal((string[])[.. asc, later.Id], Ids(await Api.Get("/tools?sort=-dailyFeeCents")));
        Assert.Equal((string[])[.. asc, later.Id], await Api.Walk("/tools?sort=-name", 1));
        Assert.Equal((string[])[later.Id, .. asc], await Api.Walk("/tools?sort=-createdAt", 1));
    }

    // TOOL-7 / RES-6: the available filter treats an overdue loan as blocking until today + 1, half-open, and in past ranges.
    [Fact]
    public async Task TOOL_7_available_filter_honours_an_overdue_loan_until_tomorrow()
    {
        var t = await Api.NewToolAsync();
        var free = await Api.NewToolAsync();
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        await Api.SetClockAsync("2026-03-05T10:00:00Z");
        Assert.Equal([free.Id], Ids(await Api.Get("/tools?availableFrom=2026-03-05&availableTo=2026-03-06")));
        Assert.Equal(new[] { t.Id, free.Id }.Order(), Ids(await Api.Get("/tools?availableFrom=2026-03-06&availableTo=2026-03-07")).Order());
        Assert.Equal([free.Id], Ids(await Api.Get("/tools?availableFrom=2026-03-01&availableTo=2026-03-02")));
    }

    // TOOL-8: from/to pair keying, repeats and order; a retired tool still answers (with its RES-6 intervals only).
    [Fact]
    public async Task TOOL_8_pair_keys_and_a_retired_tool_still_answers()
    {
        var t = await Api.NewToolAsync();
        Assert.Equal(["to"], (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-01")).ErrorKeys);
        Assert.Equal(["from"], (await Api.Get($"/tools/{t.Id}/availability?to=2026-03-01")).ErrorKeys);
        Assert.Equal(["to"], (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-05&to=2026-03-01")).ErrorKeys);
        Assert.Equal(["from", "to"], (await Api.Get($"/tools/{t.Id}/availability?from=bad")).ErrorKeys);
        Assert.Equal(["from"], (await Api.Get($"/tools/{t.Id}/availability?from=a&from=b&to=2026-03-02")).ErrorKeys);
        Assert.Equal(200, (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-01&to=2026-03-02")).Status);
        await Api.Delete($"/tools/{t.Id}", ifMatch: t.ETag);
        var r = await Api.Get($"/tools/{t.Id}/availability?from=2026-03-01&to=2026-03-02", key: (await Api.NewMemberAsync()).Key);
        Assert.Equal(200, r.Status);
        Assert.Equal(0, r.Json.GetProperty("busy").GetArrayLength());
    }

    // TOOL-8: adjacent intervals are not merged, are clipped, and are sorted by from.
    [Fact]
    public async Task TOOL_8_adjacent_intervals_are_not_merged()
    {
        var t = await Api.NewToolAsync();
        await Api.ReserveOk(t.Id, "2026-03-07", "2026-03-09");
        await Api.ReserveOk(t.Id, "2026-03-05", "2026-03-07");
        var busy = (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-06&to=2026-03-08")).Json.GetProperty("busy").EnumerateArray()
            .Select(b => (b.GetProperty("from").GetString(), b.GetProperty("to").GetString(), b.GetProperty("kind").GetString())).ToArray();
        Assert.Equal([("2026-03-06", "2026-03-07", "reservation"), ("2026-03-07", "2026-03-08", "reservation")], busy);
    }

    // TOOL-7: maxDailyFeeCents=0 is inclusive; q matches the description case-insensitively; filters combine with AND.
    [Fact]
    public async Task TOOL_7_zero_max_fee_mixed_case_description_and_combined_filters()
    {
        var free = await Api.NewToolAsync(new { dailyFeeCents = 0, description = "Has A Ladder Hook", tags = new[] { "x" } });
        await Api.NewToolAsync(new { dailyFeeCents = 1, description = "ladder hook too", tags = new[] { "x" } });
        Assert.Equal([free.Id], Ids(await Api.Get("/tools?maxDailyFeeCents=0")));
        Assert.Equal([free.Id], Ids(await Api.Get("/tools?q=LADDER%20HOOK&maxDailyFeeCents=0&tag=x")));
        Assert.Equal(2, (await Api.Get("/tools?q=ladder%20hook")).Items.Length);
    }

    // TOOL-7: includeRetired=true repeated is a validation error for staff, but forbidden for a member (step 4 first).
    [Fact]
    public async Task TOOL_7_repeated_include_retired_true_is_validation_for_staff_and_forbidden_for_a_member()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal(["includeRetired"], (await Api.Get("/tools?includeRetired=true&includeRetired=true")).ErrorKeys);
        Assert.Equal("forbidden", (await Api.Get("/tools?includeRetired=true&includeRetired=true", key: m.Key)).ProblemType);
    }
}
