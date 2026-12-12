using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reports;

/// <summary>
/// REP-2. Loans made 2030-03-01: O1 due 03-02 at 100/day, O2 and O3 due 03-03 at 300 and 50, O4 due 03-06 (today, not
/// overdue), O5 due 03-02 but returned. Today is 2030-03-06.
/// </summary>
public class OverdueTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private readonly Dictionary<string, string> _ids = new();

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        async Task<string> LendAsync(long fee, string due) =>
            await app.WalkInAsync(_staff, (await app.CreateToolAsync(dailyFeeCents: fee)).Id, (await app.CreateMemberAsync()).Id, due);
        _ids["O1"] = await LendAsync(100, "2030-03-02");
        _ids["O2"] = await LendAsync(300, "2030-03-03");
        _ids["O3"] = await LendAsync(50, "2030-03-03");
        _ids["O4"] = await LendAsync(100, "2030-03-06");
        _ids["O5"] = await LendAsync(100, "2030-03-02");
        Assert.Equal(200, (int)(await app.As(_staff).PostAsJsonAsync($"/loans/{_ids["O5"]}/return", new { condition = "good" })).StatusCode);
        await app.SetClockAsync(new DateTime(2030, 3, 6, 9, 0, 0, DateTimeKind.Utc));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Overdue_loans_are_sorted_by_days_overdue_then_id()
    {
        var response = await app.As(_staff).GetAsync("/reports/overdue");

        Assert.Equal(200, (int)response.StatusCode);
        var items = (await response.ReadJsonAsync()).GetProperty("items").EnumerateArray().ToList();
        var byId = _ids.ToDictionary(p => p.Value, p => p.Key);
        var tied = new[] { "O2", "O3" }.OrderBy(k => _ids[k], StringComparer.Ordinal);
        Assert.Equal(["O1", .. tied], items.Select(i => byId[i.GetProperty("loan").GetProperty("id").GetString()!]));
        var o1 = items[0];
        Assert.Equal(4, o1.GetProperty("daysOverdue").GetInt32());
        Assert.Equal(800, o1.GetProperty("accruedLateFeeCents").GetInt64()); // 2 × 100 × 4
        Assert.Equal("active", o1.GetProperty("loan").GetProperty("status").GetString());
        Assert.Equal("2030-03-02", o1.GetProperty("loan").GetProperty("dueDate").GetString());
        var o2 = items.Single(i => i.GetProperty("loan").GetProperty("id").GetString() == _ids["O2"]);
        Assert.Equal(3, o2.GetProperty("daysOverdue").GetInt32());
        Assert.Equal(1800, o2.GetProperty("accruedLateFeeCents").GetInt64());
    }

    [Fact]
    public async Task The_accrued_fee_is_what_a_return_today_charges()
    {
        var items = (await (await app.As(_staff).GetAsync("/reports/overdue")).ReadJsonAsync()).GetProperty("items").EnumerateArray();
        var o3 = items.Single(i => i.GetProperty("loan").GetProperty("id").GetString() == _ids["O3"]);
        var memberId = o3.GetProperty("loan").GetProperty("member").GetProperty("id").GetString()!;
        var before = await app.BalanceOfAsync(memberId);

        await app.As(_staff).PostAsJsonAsync($"/loans/{_ids["O3"]}/return", new { condition = "good" });

        Assert.Equal(o3.GetProperty("accruedLateFeeCents").GetInt64(), await app.BalanceOfAsync(memberId) - before);
    }

    [Fact]
    public async Task The_accrued_fee_uses_the_loans_fee_not_the_tools_current_fee()
    {
        var loan = await (await app.Admin().GetAsync($"/loans/{_ids["O1"]}")).ReadJsonAsync();
        await app.PatchToolAsync(loan.GetProperty("tool").GetProperty("id").GetString()!, """{"dailyFeeCents":999}""");

        var items = (await (await app.As(_staff).GetAsync("/reports/overdue")).ReadJsonAsync()).GetProperty("items").EnumerateArray();

        var o1 = items.Single(i => i.GetProperty("loan").GetProperty("id").GetString() == _ids["O1"]);
        Assert.Equal(800, o1.GetProperty("accruedLateFeeCents").GetInt64());
    }

    [Fact]
    public async Task Members_are_forbidden()
    {
        var member = await app.CreateMemberAsync();

        await (await app.As(member).GetAsync("/reports/overdue")).ShouldBeProblemAsync(403, "forbidden");
    }
}
