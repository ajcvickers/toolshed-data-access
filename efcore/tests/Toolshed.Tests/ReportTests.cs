using System.Text.Json;
using Toolshed.Tests.Support;

namespace Toolshed.Tests;

public class ReportTests(ApiFixture fixture) : ApiTest(fixture)
{
    private static JsonElement Row(Resp r, string category) =>
        r.Json.GetProperty("rows").EnumerateArray().Single(x => x.GetProperty("category").GetString() == category);

    [Fact]
    public async Task REP_1_all_categories_sorted()
    {
        var r = await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-02");
        Assert.Equal(200, r.Status);
        var rows = r.Json.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(["automotive", "cleaning", "garden", "hand-tools", "ladders", "other", "power-tools"],
            rows.Select(x => x.GetProperty("category").GetString()));
        Assert.All(rows, x =>
        {
            Assert.Equal(0, x.GetProperty("toolCount").GetInt32());
            Assert.Equal(0, x.GetProperty("loanDays").GetInt32());
            Assert.Equal(0m, x.GetProperty("utilization").GetDecimal());
            Assert.Equal(0, x.GetProperty("revenueCents").GetInt64());
        });
    }

    [Fact]
    public async Task REP_1_loan_days_and_revenue()
    {
        var a = await Api.NewToolAsync(new { category = "garden" });
        var b = await Api.NewToolAsync(new { category = "garden" });
        var loanA = await Api.WalkInOk(a.Id, (await Api.NewMemberAsync()).Id, "2026-03-04");
        await Api.SetClockAsync("2026-03-03T10:00:00Z");
        await Api.Return(loanA);
        await Api.WalkInOk(b.Id, (await Api.NewMemberAsync()).Id, "2026-03-06");
        await Api.SetClockAsync("2026-03-05T10:00:00Z");

        var garden = Row(await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-11"), "garden");
        Assert.Equal(2, garden.GetProperty("toolCount").GetInt32());
        Assert.Equal(5, garden.GetProperty("loanDays").GetInt32());     // A: 03-01..03-03 = 2, B: 03-03..03-06 = 3
        Assert.Equal(0.25m, garden.GetProperty("utilization").GetDecimal());
        Assert.Equal(1800, garden.GetProperty("revenueCents").GetInt64());

        var clipped = Row(await Api.Get("/reports/utilization?from=2026-03-02&to=2026-03-04"), "garden");
        Assert.Equal(2, clipped.GetProperty("loanDays").GetInt32());    // [03-02, 03-04): A gives 03-02, B gives 03-03
    }

    [Fact]
    public async Task REP_1_same_day_return_counts_one_day()
    {
        var t = await Api.NewToolAsync(new { category = "cleaning" });
        var loan = await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-02");
        await Api.Return(loan);
        var row = Row(await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-04"), "cleaning");
        Assert.Equal(1, row.GetProperty("loanDays").GetInt32());
        Assert.Equal(0.3333m, row.GetProperty("utilization").GetDecimal());
    }

    [Fact]
    public async Task REP_1_utilization_above_1_when_retired_tools_carried_loans()
    {
        // v0.9 C-9: loanDays counts loans of retired tools and toolCount doesn't, so utilization is not capped at 1.
        var retired = await Api.NewToolAsync(new { category = "automotive" });
        var kept = await Api.NewToolAsync(new { category = "automotive" });
        var loans = new[]
        {
            await Api.WalkInOk(retired.Id, (await Api.NewMemberAsync()).Id, "2026-03-03"),
            await Api.WalkInOk(kept.Id, (await Api.NewMemberAsync()).Id, "2026-03-03"),
        };
        await Api.SetClockAsync("2026-03-03T10:00:00Z");
        foreach (var loan in loans) await Api.Return(loan);
        Assert.Equal(204, (await Api.Delete($"/tools/{retired.Id}", ifMatch: (await Api.Get($"/tools/{retired.Id}")).ETag)).Status);

        var automotive = Row(await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-03"), "automotive");
        Assert.Equal(1, automotive.GetProperty("toolCount").GetInt32());
        Assert.Equal(4, automotive.GetProperty("loanDays").GetInt32());
        Assert.Equal(2m, automotive.GetProperty("utilization").GetDecimal()); // 4 / (1 × 2)
    }

    [Fact]
    public async Task REP_1_waiver_no_show_and_retired_tool()
    {
        var t = await Api.NewToolAsync(new { category = "ladders" });
        var m = await Api.NewMemberAsync();
        var loan = await Api.WalkInOk(t.Id, m.Id, "2026-03-02");
        await Api.SetClockAsync("2026-03-02T10:00:00Z");
        await Api.Return(loan);
        await Api.ReserveOk(t.Id, "2026-03-03", "2026-03-04", m.Key);
        await Api.SetClockAsync("2026-03-04T10:00:00Z");
        var noShow = (await Api.EntriesAsync(m.Id)).Single(e => e.GetProperty("type").GetString() == "no-show-fee");
        Assert.Equal(201, (await Api.Post($"/ledger-entries/{noShow.GetProperty("id").GetString()}/waive")).Status);
        await Api.Pay(m.Id, 100);
        var etag = (await Api.Get($"/tools/{t.Id}")).ETag;
        Assert.Equal(204, (await Api.Delete($"/tools/{t.Id}", ifMatch: etag)).Status);

        var ladders = Row(await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-11"), "ladders");
        Assert.Equal(0, ladders.GetProperty("toolCount").GetInt32());
        Assert.Equal(1, ladders.GetProperty("loanDays").GetInt32());
        Assert.Equal(0m, ladders.GetProperty("utilization").GetDecimal());
        Assert.Equal(300 + 300 - 300, ladders.GetProperty("revenueCents").GetInt64());

        // Entries posted on `to` are outside [from, to): the no-show (03-04T00:00) and its waiver drop out.
        var early = Row(await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-04"), "ladders");
        Assert.Equal(300, early.GetProperty("revenueCents").GetInt64());
    }

    [Fact]
    public async Task REP_1_grouped_by_current_category()
    {
        var t = await Api.NewToolAsync(new { category = "garden" });
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-02");
        await Api.Patch($"/tools/{t.Id}", new { category = "other" }, ifMatch: t.ETag);
        var r = await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-02");
        Assert.Equal(300, Row(r, "other").GetProperty("revenueCents").GetInt64());
        Assert.Equal(1m, Row(r, "other").GetProperty("utilization").GetDecimal());
        Assert.Equal(0, Row(r, "garden").GetProperty("revenueCents").GetInt64());
    }

    [Fact]
    public async Task REP_1_range_rules_and_role()
    {
        Assert.Equal(["to"], (await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-01")).ErrorKeys);
        Assert.Equal(["to"], (await Api.Get("/reports/utilization?from=2026-01-01&to=2027-01-03")).ErrorKeys);
        Assert.Equal(200, (await Api.Get("/reports/utilization?from=2026-01-01&to=2027-01-02")).Status);
        Assert.Equal(["from", "to"], (await Api.Get("/reports/utilization")).ErrorKeys);
        var m = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Get("/reports/utilization?from=x", key: m.Key)).ProblemType);
        var s = await Api.NewMemberAsync("staff");
        Assert.Equal(200, (await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-02", key: s.Key)).Status);
    }

    [Fact]
    public async Task REP_1_late_fee_and_its_waiver_count_in_revenue_and_half_rounding()
    {
        var tools = new List<NewTool>();
        for (var i = 0; i < 4; i++) tools.Add(await Api.NewToolAsync(new { category = "automotive", dailyFeeCents = 100 }));
        var m = await Api.NewMemberAsync();
        var loan = await Api.WalkInOk(tools[0].Id, m.Id, "2026-03-02"); // rental 100
        await Api.SetClockAsync("2026-03-05T10:00:00Z");
        Assert.Equal(200, (await Api.Return(loan)).Status);              // late 2*100*3 = 600
        var late = (await Api.EntriesAsync(m.Id)).Single(e => e.GetProperty("type").GetString() == "late-fee");
        Assert.Equal(201, (await Api.Post($"/ledger-entries/{late.GetProperty("id").GetString()}/waive")).Status);
        // window [03-01, 03-09): 8 days, 4 tools, loanDays = 4 (03-01..03-05) -> 4/32 = 0.125
        var row = Row(await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-09"), "automotive");
        Assert.Equal(4, row.GetProperty("loanDays").GetInt64());
        Assert.Equal(0.125m, row.GetProperty("utilization").GetDecimal());
        Assert.Equal(100 + 600 - 600, row.GetProperty("revenueCents").GetInt64());
        // window [03-04, 03-12): loanDays 1 (03-04) -> 1/32 = 0.03125 -> 0.0313; late fee and waiver posted 03-05
        var row2 = Row(await Api.Get("/reports/utilization?from=2026-03-04&to=2026-03-12"), "automotive");
        Assert.Equal(1, row2.GetProperty("loanDays").GetInt64());
        Assert.Equal("0.0313", row2.GetProperty("utilization").GetRawText());
        Assert.Equal(0, row2.GetProperty("revenueCents").GetInt64());
        // window [03-01, 03-05): only the rental fee
        Assert.Equal(100, Row(await Api.Get("/reports/utilization?from=2026-03-01&to=2026-03-05"), "automotive")
            .GetProperty("revenueCents").GetInt64());
    }

    [Fact]
    public async Task REP_2_overdue()
    {
        var m = await Api.NewMemberAsync();
        var early = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-02");
        var late = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-04");
        await Api.WalkInOk((await Api.NewToolAsync()).Id, (await Api.NewMemberAsync()).Id, "2026-03-10");
        await Api.SetClockAsync("2026-03-06T10:00:00Z");

        var r = await Api.Get("/reports/overdue");
        Assert.Equal(200, r.Status);
        var items = r.Items;
        Assert.Equal([early, late], items.Select(i => i.GetProperty("loan").GetProperty("id").GetString()));
        Assert.Equal([4, 2], items.Select(i => i.GetProperty("daysOverdue").GetInt32()));
        Assert.Equal([2400L, 1200L], items.Select(i => i.GetProperty("accruedLateFeeCents").GetInt64()));
        Assert.Equal("active", items[0].GetProperty("loan").GetProperty("status").GetString());
        Assert.False(r.Json.TryGetProperty("nextCursor", out _));

        var member = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Get("/reports/overdue", key: member.Key)).ProblemType);
    }

    [Fact]
    public async Task REP_2_ties_by_loan_id()
    {
        var ids = new List<string>();
        for (var i = 0; i < 3; i++) ids.Add(await Api.WalkInOk((await Api.NewToolAsync()).Id, (await Api.NewMemberAsync()).Id, "2026-03-02"));
        await Api.SetClockAsync("2026-03-04T10:00:00Z");
        var items = (await Api.Get("/reports/overdue")).Items;
        Assert.Equal(ids.Order(StringComparer.Ordinal), items.Select(i => i.GetProperty("loan").GetProperty("id").GetString()));
    }
}
