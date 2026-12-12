using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Reports;

public class OverdueReportTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    [Fact]
    public async Task REP2_lists_overdue_loans_with_days_and_accrued_fee_sorted()
    {
        var (dueDay1a, _, _) = await NewLoanAsync(days: 1, fee: 100);
        var (dueDay1b, _, _) = await NewLoanAsync(days: 1, fee: 100);
        var (dueDay3, _, _) = await NewLoanAsync(days: 3, fee: 50);
        await NewLoanAsync(days: 10);
        var (returned, _, _) = await NewLoanAsync(days: 1);
        await MoveClockAsync("2030-03-05T09:00:00Z");
        await ReturnAsync(returned);

        var report = await Api.GetJsonAsync("/reports/overdue");

        var items = report.GetProperty("items").EnumerateArray().ToList();
        string[] expected = [.. new[] { dueDay1a, dueDay1b }.Order(StringComparer.Ordinal), dueDay3];
        Assert.Equal(expected, items.Select(i => ApiClient.Id(i.GetProperty("loan"))));
        Assert.Equal([3L, 3L, 1L], items.Select(i => i.GetProperty("daysOverdue").GetInt64()));
        Assert.Equal([600L, 600L, 100L], items.Select(i => i.GetProperty("accruedLateFeeCents").GetInt64()));
        Assert.Equal("active", Str(items[0].GetProperty("loan"), "status"));
        Assert.False(report.TryGetProperty("nextCursor", out _));
    }

    [Fact]
    public async Task REP2_due_today_is_not_overdue()
    {
        await NewLoanAsync(days: 1);
        await MoveClockAsync("2030-03-02T09:00:00Z");

        Assert.Empty((await Api.GetJsonAsync("/reports/overdue")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task REP2_member_is_403()
    {
        var (_, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.GetAsync("/reports/overdue", key), 403, "forbidden");
    }
}
