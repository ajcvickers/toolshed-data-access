using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Tools;

namespace Toolshed.Tests.Reports;

/// <summary>REP-1 edges: the revenue window's bounds, active-loan ends, retired tools and the current category. Today starts at 2030-03-01.</summary>
public class UtilizationEdgeTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static Task SetDateAsync(ToolshedApp app, int day) =>
        app.SetClockAsync(new DateTime(2030, 3, day, 9, 0, 0, DateTimeKind.Utc));

    private async Task<JsonElement> RowAsync(string category, string from, string to)
    {
        var response = await app.As(_staff).GetAsync($"/reports/utilization?from={from}&to={to}");
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.ReadJsonAsync()).GetProperty("rows").EnumerateArray()
            .Single(r => r.GetProperty("category").GetString() == category);
    }

    [Fact]
    public async Task Revenue_counts_an_entry_posted_exactly_at_from_and_not_one_posted_exactly_at_to()
    {
        // A no-show for 03-02 is posted at 2030-03-03T00:00:00Z.
        await app.ReserveAsync(_member, (await app.CreateToolAsync(category: "garden", dailyFeeCents: 300)).Id, "2030-03-02", "2030-03-03");
        await SetDateAsync(app, 4);

        Assert.Equal(300, (await RowAsync("garden", "2030-03-03", "2030-03-04")).GetProperty("revenueCents").GetInt64());
        Assert.Equal(0, (await RowAsync("garden", "2030-03-02", "2030-03-03")).GetProperty("revenueCents").GetInt64());
    }

    [Fact]
    public async Task An_active_loan_runs_through_today_whether_or_not_it_is_overdue()
    {
        await app.WalkInAsync(_staff, (await app.CreateToolAsync(category: "ladders")).Id, _member.Id, "2030-03-03"); // overdue by 03-05
        await app.WalkInAsync(_staff, (await app.CreateToolAsync(category: "garden")).Id, _member.Id, "2030-03-09"); // not yet due
        await SetDateAsync(app, 5);

        // Both occupy [03-01, 03-06): five days.
        Assert.Equal(5, (await RowAsync("ladders", "2030-03-01", "2030-03-11")).GetProperty("loanDays").GetInt64());
        Assert.Equal(5, (await RowAsync("garden", "2030-03-01", "2030-03-11")).GetProperty("loanDays").GetInt64());
    }

    [Fact]
    public async Task A_retired_tool_keeps_its_loan_days_and_revenue_but_is_not_counted()
    {
        var tool = await app.CreateToolAsync(category: "cleaning", dailyFeeCents: 300);
        var loanId = await app.WalkInAsync(_staff, tool.Id, _member.Id, "2030-03-03");
        await SetDateAsync(app, 3);
        Assert.Equal(200, (int)(await app.As(_staff).PostAsJsonAsync($"/loans/{loanId}/return", new { condition = "good" })).StatusCode);
        await PatchToolTests.RetireAsync(app, tool);

        var row = await RowAsync("cleaning", "2030-03-01", "2030-03-05");

        Assert.Equal(0, row.GetProperty("toolCount").GetInt64());
        Assert.Equal(2, row.GetProperty("loanDays").GetInt64());
        Assert.Equal(600, row.GetProperty("revenueCents").GetInt64());
        Assert.Equal(0, row.GetProperty("utilization").GetDecimal());
    }

    [Fact]
    public async Task Utilization_can_exceed_1_because_retired_tools_keep_their_loan_days()
    {
        // REP-1 (v0.9 C-9): loanDays counts retired tools' loans, toolCount doesn't, and the ratio is not capped.
        var kept = await app.CreateToolAsync(category: "ladders");
        var retired = await app.CreateToolAsync(category: "ladders");
        await app.WalkInAsync(_staff, kept.Id, _member.Id, "2030-03-03");
        var loanId = await app.WalkInAsync(_staff, retired.Id, _member.Id, "2030-03-03");
        await SetDateAsync(app, 3);
        Assert.Equal(200, (int)(await app.As(_staff).PostAsJsonAsync($"/loans/{loanId}/return", new { condition = "good" })).StatusCode);
        var current = (await app.Admin().GetAsync($"/tools/{retired.Id}")).Headers.ETag!.Tag; // the return may have changed it
        await PatchToolTests.RetireAsync(app, retired with { ETag = current });

        var row = await RowAsync("ladders", "2030-03-01", "2030-03-03");

        Assert.Equal(1, row.GetProperty("toolCount").GetInt64());
        Assert.Equal(4, row.GetProperty("loanDays").GetInt64());
        Assert.Equal(2.0m, row.GetProperty("utilization").GetDecimal());
    }

    [Fact]
    public async Task Loans_and_revenue_follow_the_tools_current_category()
    {
        var tool = await app.CreateToolAsync(category: "garden", dailyFeeCents: 300);
        await app.WalkInAsync(_staff, tool.Id, _member.Id, "2030-03-03");
        await app.PatchToolAsync(tool.Id, """{"category":"automotive"}""");

        var garden = await RowAsync("garden", "2030-03-01", "2030-03-02");
        var automotive = await RowAsync("automotive", "2030-03-01", "2030-03-02");

        Assert.Equal((0L, 0L, 0L), (garden.GetProperty("toolCount").GetInt64(), garden.GetProperty("loanDays").GetInt64(), garden.GetProperty("revenueCents").GetInt64()));
        Assert.Equal((1L, 1L, 600L), (automotive.GetProperty("toolCount").GetInt64(), automotive.GetProperty("loanDays").GetInt64(), automotive.GetProperty("revenueCents").GetInt64()));
    }

    [Fact]
    public async Task The_overdue_report_includes_a_checked_out_reservation()
    {
        var reservationId = await app.ReserveAsync(_member, (await app.CreateToolAsync(dailyFeeCents: 100)).Id, "2030-03-01", "2030-03-02");
        var loanId = await app.CheckOutAsync(_staff, reservationId);
        await SetDateAsync(app, 4);

        var items = (await (await app.As(_staff).GetAsync("/reports/overdue")).ReadJsonAsync()).GetProperty("items").EnumerateArray().ToList();

        var item = Assert.Single(items);
        Assert.Equal(loanId, item.GetProperty("loan").GetProperty("id").GetString());
        Assert.Equal(2, item.GetProperty("daysOverdue").GetInt32());
        Assert.Equal(400, item.GetProperty("accruedLateFeeCents").GetInt64());
    }
}
