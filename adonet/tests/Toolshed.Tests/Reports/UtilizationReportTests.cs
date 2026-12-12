using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Reports;

public class UtilizationReportTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private static readonly string[] Categories =
        ["automotive", "cleaning", "garden", "hand-tools", "ladders", "other", "power-tools"];

    private async Task<Dictionary<string, JsonElement>> ReportAsync(string from, string to)
    {
        var report = await Api.GetJsonAsync($"/reports/utilization?from={from}&to={to}");
        var rows = report.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(Categories, rows.Select(r => r.GetProperty("category").GetString()));
        return rows.ToDictionary(r => r.GetProperty("category").GetString()!);
    }

    [Fact]
    public async Task REP1_every_category_appears_even_without_tools()
    {
        var rows = await ReportAsync(Day(0), Day(1));

        Assert.All(rows.Values, r =>
        {
            Assert.Equal(0, r.GetProperty("toolCount").GetInt64());
            Assert.Equal(0, r.GetProperty("loanDays").GetInt64());
            Assert.Equal(0, r.GetProperty("utilization").GetDecimal());
            Assert.Equal(0, r.GetProperty("revenueCents").GetInt64());
        });
    }

    [Fact]
    public async Task REP1_loan_days_tool_count_utilization_and_revenue()
    {
        // Garden: two tools. One loan of 3 days returned on time, one active loan, both within the window.
        var (returned, _, _) = await NewLoanAsync(days: 3, fee: 100);
        var garden1 = await ToolAsync(new { category = "garden", dailyFeeCents = 200 });
        await ToolAsync(new { category = "garden" });
        var (memberId, _) = await Api.CreateMemberAsync();
        await ApiClient.ExpectAsync(await WalkInAsync(garden1, memberId, Day(2)), 201);
        await MoveClockAsync("2030-03-04T09:00:00Z");
        await ReturnAsync(returned);

        var rows = await ReportAsync(Day(0), Day(10));

        var garden = rows["garden"];
        Assert.Equal(2, garden.GetProperty("toolCount").GetInt64());
        // Active, overdue loan from day 0: counts until today + 1 = day 4.
        Assert.Equal(4, garden.GetProperty("loanDays").GetInt64());
        Assert.Equal(0.2m, garden.GetProperty("utilization").GetDecimal());
        Assert.Equal(400, garden.GetProperty("revenueCents").GetInt64());
        var power = rows["power-tools"];
        Assert.Equal(1, power.GetProperty("toolCount").GetInt64());
        Assert.Equal(3, power.GetProperty("loanDays").GetInt64());
        Assert.Equal(0.3m, power.GetProperty("utilization").GetDecimal());
        Assert.Equal(300, power.GetProperty("revenueCents").GetInt64());
    }

    [Fact]
    public async Task REP1_window_clips_loan_days_and_same_day_return_counts_one()
    {
        var (loanId, _, _) = await NewLoanAsync(days: 5);
        await ReturnAsync(loanId);
        var (longLoan, _, _) = await NewLoanAsync(days: 10);
        await MoveClockAsync("2030-03-08T09:00:00Z");
        await ReturnAsync(longLoan);

        var rows = await ReportAsync(Day(3), Day(5));

        Assert.Equal(2, rows["power-tools"].GetProperty("loanDays").GetInt64());
        Assert.Equal(1 + 7, (await ReportAsync(Day(0), Day(30)))["power-tools"].GetProperty("loanDays").GetInt64());
    }

    [Fact]
    public async Task REP1_retired_tools_count_for_loan_days_and_revenue_but_not_tool_count()
    {
        var (loanId, toolId, _) = await NewLoanAsync(days: 2, fee: 50);
        await ReturnAsync(loanId);
        await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey, ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        var power = (await ReportAsync(Day(0), Day(5)))["power-tools"];

        Assert.Equal(0, power.GetProperty("toolCount").GetInt64());
        Assert.Equal(1, power.GetProperty("loanDays").GetInt64());
        Assert.Equal(0, power.GetProperty("utilization").GetDecimal());
        Assert.Equal(100, power.GetProperty("revenueCents").GetInt64());
    }

    [Fact]
    public async Task REP1_utilization_is_not_capped_when_retired_tools_add_loan_days()
    {
        // Two power tools out for the whole one-day window, then retired; one power tool still in service.
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var (loanId, toolId, _) = await NewLoanAsync(days: 1, fee: 0);
            await MoveClockAsync("2030-03-02T09:00:00Z");
            await ReturnAsync(loanId);
            await ApiClient.ExpectAsync(await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey,
                ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}"))), 204);
            await MoveClockAsync("2030-03-01T10:00:00Z");
        }
        await ToolAsync(new { category = "power-tools" });

        var power = (await ReportAsync(Day(0), Day(1)))["power-tools"];

        Assert.Equal(1, power.GetProperty("toolCount").GetInt64());
        Assert.Equal(2, power.GetProperty("loanDays").GetInt64());
        Assert.Equal(2, power.GetProperty("utilization").GetDecimal());
    }

    [Fact]
    public async Task REP1_revenue_counts_charges_and_waivers_by_their_own_postedAt_but_not_payments()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        await Api.ReserveAsync(key, await ToolAsync(new { category = "ladders", dailyFeeCents = 70 }), Day(1), Day(2));
        var (loanId, _, _) = await NewLoanAsync(days: 1, fee: 10, memberId: memberId);
        await Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, new { amountCents = 999 });
        await MoveClockAsync("2030-03-05T09:00:00Z");
        await ReturnAsync(loanId); // due day 1, returned day 4: 2 × 10 × 3 = 60
        var lateFee = await EntryIdAsync(memberId, "late-fee");
        await MoveClockAsync("2030-03-07T09:00:00Z");
        await Api.PostAsync($"/ledger-entries/{lateFee}/waive", ApiClient.AdminKey);

        Assert.Equal(70, (await ReportAsync(Day(0), Day(5)))["ladders"].GetProperty("revenueCents").GetInt64());
        Assert.Equal(10 + 60, (await ReportAsync(Day(0), Day(5)))["power-tools"].GetProperty("revenueCents").GetInt64());
        Assert.Equal(10 + 60 - 60, (await ReportAsync(Day(0), Day(7)))["power-tools"].GetProperty("revenueCents").GetInt64());
        Assert.Equal(-60, (await ReportAsync(Day(6), Day(7)))["power-tools"].GetProperty("revenueCents").GetInt64());
    }

    [Fact]
    public async Task REP1_tools_are_grouped_by_current_category()
    {
        var (loanId, toolId, _) = await NewLoanAsync(days: 1, fee: 10);
        await ReturnAsync(loanId);
        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { category = "cleaning" },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        var rows = await ReportAsync(Day(0), Day(2));

        Assert.Equal(10, rows["cleaning"].GetProperty("revenueCents").GetInt64());
        Assert.Equal(0, rows["power-tools"].GetProperty("revenueCents").GetInt64());
    }

    [Theory]
    [InlineData("from={0}&to={0}", "to")]
    [InlineData("from={0}&to={1}", "to")]
    [InlineData("to={0}", "from")]
    [InlineData("", "from", "to")]
    public async Task REP1_validation(string template, params string[] keys) =>
        await Problem.AssertValidationAsync(
            await Api.GetAsync($"/reports/utilization?{string.Format(template, Day(0), Day(367))}", ApiClient.AdminKey), keys);

    [Fact]
    public async Task REP1_member_is_403()
    {
        var (_, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.GetAsync($"/reports/utilization?from={Day(0)}&to={Day(1)}", key), 403, "forbidden");
        Assert.Equal(200, (int)(await Api.GetAsync($"/reports/utilization?from={Day(0)}&to={Day(366)}", ApiClient.AdminKey)).StatusCode);
    }
}
