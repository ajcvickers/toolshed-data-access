using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Tools;

namespace Toolshed.Tests.Reservations;

/// <summary>
/// RES-3: requests that break two business rules at once get the earlier rule's error, for staff-made reservations and for
/// walk-in loans (LOAN-1). Today is 2030-03-01.
/// </summary>
public class BookingRuleOrderTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public static TheoryData<string> Forms => new() { "reservation", "walk-in" };

    /// <summary>Books <paramref name="toolId"/> for <paramref name="member"/> over [03-02, 03-03) or as a walk-in due 03-03.</summary>
    private Task<HttpResponseMessage> BookAsync(string form, TestMember member, string toolId) => form == "reservation"
        ? app.As(_staff).PostAsJsonAsync("/reservations", new { toolId, memberId = member.Id, startDate = "2030-03-02", endDate = "2030-03-03" })
        : app.As(_staff).PostAsJsonAsync("/loans", new { toolId, memberId = member.Id, dueDate = "2030-03-03" });

    /// <summary>A member owing 5200 (a walk-in at 2600 a day for two days), which is one active item.</summary>
    private async Task<TestMember> MemberOverTheBalanceLimitAsync()
    {
        var member = await app.CreateMemberAsync();
        await app.WalkInAsync(_staff, (await app.CreateToolAsync(dailyFeeCents: 2600)).Id, member.Id, "2030-03-03");
        Assert.Equal(5200, await app.BalanceOfAsync(member.Id));
        return member;
    }

    private async Task FillActiveItemsAsync(TestMember member, int count)
    {
        for (var i = 0; i < count; i++)
        {
            await app.ReserveAsync(member, (await app.CreateToolAsync()).Id, "2030-03-10", "2030-03-11");
        }
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task An_unavailable_tool_comes_before_a_suspended_member(string form)
    {
        var member = await app.CreateMemberAsync();
        await app.SetStatusAsync(member.Id, "suspended");
        var broken = await app.CreateToolAsync(condition: "broken");

        await (await BookAsync(form, member, broken.Id)).ShouldBeProblemAsync(409, "tool-unavailable");
    }

    [Fact]
    public async Task A_walk_in_of_a_lent_tool_comes_before_a_suspended_member()
    {
        var member = await app.CreateMemberAsync();
        var tool = await app.CreateToolAsync();
        await app.WalkInAsync(_staff, tool.Id, (await app.CreateMemberAsync()).Id, "2030-03-02");
        await app.SetStatusAsync(member.Id, "suspended");

        await (await BookAsync("walk-in", member, tool.Id)).ShouldBeProblemAsync(409, "tool-unavailable");
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task A_suspended_member_comes_before_the_balance_limit(string form)
    {
        var member = await MemberOverTheBalanceLimitAsync();
        await app.SetStatusAsync(member.Id, "suspended");

        await (await BookAsync(form, member, (await app.CreateToolAsync()).Id)).ShouldBeProblemAsync(403, "member-suspended");
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task The_balance_limit_comes_before_the_active_item_limit(string form)
    {
        var member = await app.CreateMemberAsync();
        await FillActiveItemsAsync(member, 2);
        await app.WalkInAsync(_staff, (await app.CreateToolAsync(dailyFeeCents: 2600)).Id, member.Id, "2030-03-03");
        Assert.Equal(5200, await app.BalanceOfAsync(member.Id)); // and three active items

        await (await BookAsync(form, member, (await app.CreateToolAsync()).Id)).ShouldBeProblemAsync(409, "balance-limit-exceeded");
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task The_active_item_limit_comes_before_a_conflict(string form)
    {
        var member = await app.CreateMemberAsync();
        await FillActiveItemsAsync(member, 3);
        var tool = await app.CreateToolAsync();
        await app.ReserveAsync(await app.CreateMemberAsync(), tool.Id, "2030-03-01", "2030-03-04");

        await (await BookAsync(form, member, tool.Id)).ShouldBeProblemAsync(409, "active-limit-exceeded");
    }
}
