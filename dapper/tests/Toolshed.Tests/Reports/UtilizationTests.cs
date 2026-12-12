using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;
using Toolshed.Tests.Tools;

namespace Toolshed.Tests.Reports;

/// <summary>
/// REP-1. The story (today ends at 2030-03-05):
/// 03-01: L1 garden G1 (100/day) to A due 03-04; L2 power P1 (300/day) to B due 03-03; R1 garden G2 (200/day) for C on
/// 03-02 (a no-show, fee 200 at 03-03T00:00).
/// 03-03: L2 returned on time; G3 (garden, free) lent and returned the same day, then retired.
/// 03-05: L1 returned a day late (late fee 200); the no-show fee waived (−200); L3 garden G2 to C due 03-08 (rental 600);
/// a payment of 50.
/// </summary>
public class UtilizationTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        var (a, b, c, d) = (await app.CreateMemberAsync(), await app.CreateMemberAsync(), await app.CreateMemberAsync(), await app.CreateMemberAsync());
        var g1 = await app.CreateToolAsync(category: "garden", dailyFeeCents: 100);
        var g2 = await app.CreateToolAsync(category: "garden", dailyFeeCents: 200);
        var g3 = await app.CreateToolAsync(category: "garden", dailyFeeCents: 0);
        var p1 = await app.CreateToolAsync(category: "power-tools", dailyFeeCents: 300);

        var l1 = await app.WalkInAsync(_staff, g1.Id, a.Id, "2030-03-04");
        var l2 = await app.WalkInAsync(_staff, p1.Id, b.Id, "2030-03-03");
        await app.ReserveAsync(c, g2.Id, "2030-03-02", "2030-03-03");

        await app.SetClockAsync(new DateTime(2030, 3, 3, 10, 0, 0, DateTimeKind.Utc));
        await ReturnAsync(l2);
        await ReturnAsync(await app.WalkInAsync(_staff, g3.Id, d.Id, "2030-03-04"));
        await PatchToolTests.RetireAsync(app, g3);

        await app.SetClockAsync(new DateTime(2030, 3, 5, 10, 0, 0, DateTimeKind.Utc));
        await ReturnAsync(l1);
        var noShow = (await (await app.Admin().GetAsync($"/members/{c.Id}/statement?from=2030-03-01&to=2030-03-05")).ReadJsonAsync())
            .GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("type").GetString() == "no-show-fee");
        Assert.Equal(201, (int)(await app.As(_staff).PostAsync($"/ledger-entries/{noShow.GetProperty("id").GetString()}/waive", null)).StatusCode);
        await app.WalkInAsync(_staff, g2.Id, c.Id, "2030-03-08");
        Assert.Equal(201, (int)(await app.As(_staff).PostAsJsonAsync($"/members/{a.Id}/payments", new { amountCents = 50 })).StatusCode);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task ReturnAsync(string loanId) =>
        Assert.Equal(200, (int)(await app.As(_staff).PostAsJsonAsync($"/loans/{loanId}/return", new { condition = "good" })).StatusCode);

    private async Task<Dictionary<string, JsonElement>> RowsAsync(string query)
    {
        var response = await app.As(_staff).GetAsync("/reports/utilization" + query);
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var rows = (await response.ReadJsonAsync()).GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(
            ["automotive", "cleaning", "garden", "hand-tools", "ladders", "other", "power-tools"],
            rows.Select(r => r.GetProperty("category").GetString()));
        return rows.ToDictionary(r => r.GetProperty("category").GetString()!);
    }

    private static void AssertRow(JsonElement row, int toolCount, int loanDays, decimal utilization, long revenueCents)
    {
        Assert.Equal(toolCount, row.GetProperty("toolCount").GetInt32());
        Assert.Equal(loanDays, row.GetProperty("loanDays").GetInt32());
        Assert.Equal(utilization, row.GetProperty("utilization").GetDecimal());
        Assert.Equal(revenueCents, row.GetProperty("revenueCents").GetInt64());
    }

    [Fact]
    public async Task Every_category_gets_a_row_with_loans_and_revenue_in_the_range()
    {
        var rows = await RowsAsync("?from=2030-03-01&to=2030-03-06");

        // garden: L1 [03-01,03-05) 4 days + G3 [03-03,03-04) 1 day + L3 [03-05, today + 1) 1 day, over 2 unretired tools;
        // revenue 300 + 200 + 200 − 200 + 600.
        AssertRow(rows["garden"], toolCount: 2, loanDays: 6, utilization: 0.6m, revenueCents: 1100);
        AssertRow(rows["power-tools"], toolCount: 1, loanDays: 2, utilization: 0.4m, revenueCents: 600);
        foreach (var empty in new[] { "automotive", "cleaning", "hand-tools", "ladders", "other" })
        {
            AssertRow(rows[empty], toolCount: 0, loanDays: 0, utilization: 0m, revenueCents: 0);
        }
    }

    [Fact]
    public async Task Loan_days_are_clipped_and_revenue_counts_entries_before_the_to_date()
    {
        var rows = await RowsAsync("?from=2030-03-02&to=2030-03-05");

        // garden: L1 [03-02,03-05) 3 + G3 1; only the no-show fee (03-03T00:00) is posted in [03-02, 03-05).
        AssertRow(rows["garden"], toolCount: 2, loanDays: 4, utilization: 0.6667m, revenueCents: 200);
        AssertRow(rows["power-tools"], toolCount: 1, loanDays: 1, utilization: 0.3333m, revenueCents: 0);
    }

    [Fact]
    public async Task Utilization_rounds_half_away_from_zero()
    {
        var ladders = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => app.CreateToolAsync(category: "ladders", dailyFeeCents: 0)));
        var member = await app.CreateMemberAsync();
        await ReturnAsync(await app.WalkInAsync(_staff, ladders[0].Id, member.Id, "2030-03-06"));

        var rows = await RowsAsync("?from=2030-03-01&to=2030-03-09");

        AssertRow(rows["ladders"], toolCount: 4, loanDays: 1, utilization: 0.0313m, revenueCents: 0); // 1/32 = 0.03125
        var raw = (await (await app.As(_staff).GetAsync("/reports/utilization?from=2030-03-01&to=2030-03-09")).Content.ReadAsStringAsync());
        Assert.Contains("\"utilization\":0.0313", raw);
    }

    [Theory]
    [InlineData("", "from,to")]
    [InlineData("?from=2030-03-01", "to")]
    [InlineData("?from=2030-03-01&to=2030-03-01", "to")]
    [InlineData("?from=2030-03-02&to=2030-03-01", "to")]
    [InlineData("?from=2029-03-01&to=2030-03-03", "to")]
    [InlineData("?from=x&to=2030-03-01", "from")]
    [InlineData("?from=2030-03-01&from=2030-03-01&to=2030-03-02", "from")]
    public async Task Invalid_ranges_are_keyed(string query, string keys)
    {
        await CreateMemberTests.AssertValidationKeysAsync(await app.As(_staff).GetAsync("/reports/utilization" + query), keys.Split(','));
    }

    [Fact]
    public async Task A_366_day_range_is_allowed()
    {
        await RowsAsync("?from=2029-03-02&to=2030-03-03");
    }

    [Fact]
    public async Task Members_are_forbidden_even_with_a_bad_range()
    {
        var member = await app.CreateMemberAsync();

        await (await app.As(member).GetAsync("/reports/utilization")).ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Suspended_staff_can_still_read_reports()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(staff.Id, "suspended");

        Assert.Equal(200, (int)(await app.As(staff).GetAsync("/reports/utilization?from=2030-03-01&to=2030-03-02")).StatusCode);
    }
}
