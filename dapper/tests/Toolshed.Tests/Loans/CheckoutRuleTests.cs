using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

/// <summary>
/// LOAN-1 reservation form: rule 2 (the tool has an active loan) and the rules it does not re-check (suspension, balance,
/// active-item limit). Today is 2030-03-01.
/// </summary>
public class CheckoutRuleTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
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

    private Task<HttpResponseMessage> CheckOutAsync(string reservationId) =>
        app.As(_staff).PostAsJsonAsync("/loans", new { reservationId });

    [Fact]
    public async Task A_tool_still_out_on_an_overdue_loan_is_unavailable()
    {
        var tool = await app.CreateToolAsync();
        await app.WalkInAsync(_staff, tool.Id, (await app.CreateMemberAsync()).Id, "2030-03-03");
        var reservationId = await app.ReserveAsync(_member, tool.Id, "2030-03-03", "2030-03-05");
        await app.SetClockAsync(new DateTime(2030, 3, 3, 9, 0, 0, DateTimeKind.Utc)); // the walk-in is due today, not returned

        await (await CheckOutAsync(reservationId)).ShouldBeProblemAsync(409, "tool-unavailable");
    }

    [Fact]
    public async Task A_member_suspended_since_reserving_can_still_check_out()
    {
        var reservationId = await app.ReserveAsync(_member, (await app.CreateToolAsync()).Id, "2030-03-01", "2030-03-02");
        await app.SetStatusAsync(_member.Id, "suspended");

        Assert.Equal(201, (int)(await CheckOutAsync(reservationId)).StatusCode);
    }

    [Fact]
    public async Task A_member_over_the_balance_limit_can_still_check_out()
    {
        var reservationId = await app.ReserveAsync(_member, (await app.CreateToolAsync()).Id, "2030-03-01", "2030-03-02");
        await app.WalkInAsync(_staff, (await app.CreateToolAsync(dailyFeeCents: 2600)).Id, _member.Id, "2030-03-03");
        Assert.Equal(5200, await app.BalanceOfAsync(_member.Id));

        Assert.Equal(201, (int)(await CheckOutAsync(reservationId)).StatusCode);
    }

    [Fact]
    public async Task A_member_at_the_active_item_limit_can_still_check_out()
    {
        var first = await app.ReserveAsync(_member, (await app.CreateToolAsync()).Id, "2030-03-01", "2030-03-02");
        await app.ReserveAsync(_member, (await app.CreateToolAsync()).Id, "2030-03-05", "2030-03-06");
        await app.ReserveAsync(_member, (await app.CreateToolAsync()).Id, "2030-03-07", "2030-03-08");

        Assert.Equal(201, (int)(await CheckOutAsync(first)).StatusCode);
    }
}
