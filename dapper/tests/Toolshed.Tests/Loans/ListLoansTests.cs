using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Loans;

/// <summary>
/// LOAN-6. Every test starts from the same loans; today is 2030-03-05:
/// L1 alice drill 03-01 (returned), L2 bob saw 03-01 due 03-03 (active, overdue), L3 alice drill 03-02 due 03-10 (active),
/// L4 bob hammer 03-02 (returned), L5 alice hammer 03-05 due 03-06 (active).
/// </summary>
public class ListLoansTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _alice = null!, _bob = null!, _staff = null!;
    private TestTool _drill = null!, _saw = null!, _hammer = null!;
    private readonly Dictionary<string, string> _ids = new();

    private static readonly Dictionary<string, string> CheckoutDates = new()
    {
        ["L1"] = "2030-03-01", ["L2"] = "2030-03-01", ["L3"] = "2030-03-02", ["L4"] = "2030-03-02", ["L5"] = "2030-03-05",
    };

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _alice = await app.CreateMemberAsync();
        _bob = await app.CreateMemberAsync();
        _staff = await app.CreateMemberAsync("staff");
        _drill = await app.CreateToolAsync();
        _saw = await app.CreateToolAsync();
        _hammer = await app.CreateToolAsync();
        _ids["L1"] = await app.WalkInAsync(_staff, _drill.Id, _alice.Id, "2030-03-02");
        _ids["L2"] = await app.WalkInAsync(_staff, _saw.Id, _bob.Id, "2030-03-03");
        await app.SetClockAsync(new DateTime(2030, 3, 2, 9, 0, 0, DateTimeKind.Utc));
        await ReturnAsync("L1");
        _ids["L3"] = await app.WalkInAsync(_staff, _drill.Id, _alice.Id, "2030-03-10");
        _ids["L4"] = await app.WalkInAsync(_staff, _hammer.Id, _bob.Id, "2030-03-03");
        await app.SetClockAsync(new DateTime(2030, 3, 5, 9, 0, 0, DateTimeKind.Utc));
        await ReturnAsync("L4");
        _ids["L5"] = await app.WalkInAsync(_staff, _hammer.Id, _alice.Id, "2030-03-06");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task ReturnAsync(string key)
    {
        var response = await app.As(_staff).PostAsJsonAsync($"/loans/{_ids[key]}/return", new { condition = "good" });
        Assert.Equal(200, (int)response.StatusCode);
    }

    private async Task<(List<string> Keys, string? NextCursor)> ListAsync(string query, HttpClient? client = null)
    {
        var response = await (client ?? app.Admin()).GetAsync("/loans" + query);
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        var byId = _ids.ToDictionary(p => p.Value, p => p.Key);
        var next = body.GetProperty("nextCursor");
        return (body.GetProperty("items").EnumerateArray().Select(i => byId[i.GetProperty("id").GetString()!]).ToList(),
            next.ValueKind == JsonValueKind.Null ? null : next.GetString());
    }

    /// <summary>The expected order: checkoutDate descending, then id ascending.</summary>
    private List<string> Ordered(params string[] keys) =>
        keys.OrderByDescending(k => CheckoutDates[k], StringComparer.Ordinal).ThenBy(k => _ids[k], StringComparer.Ordinal).ToList();

    [Fact]
    public async Task Staff_see_every_loan_by_checkout_date_descending_then_id()
    {
        var (keys, next) = await ListAsync("");

        Assert.Equal(Ordered("L1", "L2", "L3", "L4", "L5"), keys);
        Assert.Null(next);
    }

    [Fact]
    public async Task Items_are_full_loan_resources()
    {
        var body = await (await app.Admin().GetAsync($"/loans?toolId={_saw.Id}")).ReadJsonAsync();

        var loan = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal(_saw.Id, loan.GetProperty("tool").GetProperty("id").GetString());
        Assert.Equal(_bob.Id, loan.GetProperty("member").GetProperty("id").GetString());
        Assert.Equal("2030-03-03", loan.GetProperty("dueDate").GetString());
        Assert.Equal("active", loan.GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_member_sees_only_their_own()
    {
        Assert.Equal(Ordered("L1", "L3", "L5"), (await ListAsync("", app.As(_alice))).Keys);
        Assert.Empty((await ListAsync($"?memberId={_bob.Id}", app.As(_alice))).Keys);
        Assert.Equal(Ordered("L2", "L4"), (await ListAsync($"?memberId={_bob.Id}", app.As(_staff))).Keys);
    }

    [Theory]
    [InlineData("?status=returned", "L1,L4")]
    [InlineData("?status=active&status=returned&status=active", "L1,L2,L3,L4,L5")]
    [InlineData("?overdue=true", "L2")]
    [InlineData("?overdue=false", "L1,L2,L3,L4,L5")]
    [InlineData("?overdue=true&status=returned", "")]
    public async Task Status_and_overdue_filter(string query, string expected)
    {
        var (keys, _) = await ListAsync(query);

        Assert.Equal(expected == "" ? [] : Ordered(expected.Split(',')), keys);
    }

    [Fact]
    public async Task Filters_combine()
    {
        Assert.Equal(["L3"], (await ListAsync($"?toolId={_drill.Id}&status=active")).Keys);
        Assert.Equal(Ordered("L1", "L3"), (await ListAsync($"?toolId={_drill.Id}&memberId={_alice.Id}")).Keys);
    }

    [Theory]
    [InlineData("?memberId=nope")]
    [InlineData("?memberId=")]
    [InlineData("?toolId=")]
    [InlineData("?toolId=0123456789abcdef0123456789abcdef")]
    public async Task Unknown_or_empty_ids_give_an_empty_list(string query)
    {
        Assert.Empty((await ListAsync(query)).Keys);
    }

    [Theory]
    [InlineData("?overdue=yes", "overdue")]
    [InlineData("?overdue=", "overdue")]
    [InlineData("?overdue=true&overdue=true", "overdue")]
    [InlineData("?toolId=a&toolId=a", "toolId")]
    [InlineData("?memberId=a&memberId=b", "memberId")]
    [InlineData("?status=bogus", "status")]
    [InlineData("?status=Active&limit=101", "limit,status")]
    public async Task Invalid_parameters_are_keyed(string query, string keys)
    {
        await CreateMemberTests.AssertValidationKeysAsync(await app.Admin().GetAsync("/loans" + query), keys.Split(','));
    }

    [Fact]
    public async Task Walking_one_at_a_time_returns_each_once_in_order()
    {
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var (keys, next) = await ListAsync("?limit=1" + (cursor is null ? "" : "&cursor=" + cursor));
            Assert.Single(keys);
            seen.AddRange(keys);
            cursor = next;
        } while (cursor is not null);

        Assert.Equal(Ordered("L1", "L2", "L3", "L4", "L5"), seen);
    }

    [Fact]
    public async Task A_cursor_is_tied_to_the_callers_scope()
    {
        var (_, staffCursor) = await ListAsync("?limit=1");
        Assert.NotNull(staffCursor);

        var response = await app.As(_alice).GetAsync("/loans?limit=1&cursor=" + staffCursor);

        await response.ShouldBeProblemAsync(400, "invalid-cursor");
    }

    [Fact]
    public async Task A_cursor_is_tied_to_its_member_and_tool_filters()
    {
        var (_, byMember) = await ListAsync($"?limit=1&memberId={_alice.Id}");
        var (_, byTool) = await ListAsync($"?limit=1&toolId={_drill.Id}");
        Assert.NotNull(byMember);
        Assert.NotNull(byTool);

        Assert.Single((await ListAsync($"?limit=1&memberId={_alice.Id}&cursor=" + byMember)).Keys);
        Assert.Single((await ListAsync($"?limit=1&toolId={_drill.Id}&cursor=" + byTool)).Keys);
        await (await app.Admin().GetAsync($"/loans?limit=1&memberId={_bob.Id}&cursor=" + byMember)).ShouldBeProblemAsync(400, "invalid-cursor");
        await (await app.Admin().GetAsync($"/loans?limit=1&toolId={_hammer.Id}&cursor=" + byTool)).ShouldBeProblemAsync(400, "invalid-cursor");
    }

    [Fact]
    public async Task A_cursor_is_tied_to_its_filters()
    {
        var (_, cursor) = await ListAsync("?limit=1&status=active&status=returned");

        Assert.Single((await ListAsync("?limit=1&status=returned&status=active&status=active&cursor=" + cursor)).Keys);
        await (await app.Admin().GetAsync("/loans?limit=1&cursor=" + cursor)).ShouldBeProblemAsync(400, "invalid-cursor");
        await (await app.Admin().GetAsync("/reservations?limit=1&cursor=" + cursor))
            .ShouldBeProblemAsync(400, "invalid-cursor");
    }

    [Fact]
    public async Task A_loan_due_today_is_not_overdue()
    {
        await app.SetClockAsync(new DateTime(2030, 3, 6, 9, 0, 0, DateTimeKind.Utc)); // L5 is due today

        Assert.Equal(["L2"], (await ListAsync("?overdue=true")).Keys);
    }

    [Fact]
    public async Task Overdue_false_is_the_same_filter_as_no_overdue()
    {
        var (_, cursor) = await ListAsync("?limit=2&overdue=false");

        Assert.Equal(2, (await ListAsync("?limit=2&cursor=" + cursor)).Keys.Count);
        await (await app.Admin().GetAsync("/loans?limit=2&overdue=true&cursor=" + cursor)).ShouldBeProblemAsync(400, "invalid-cursor");
    }
}
