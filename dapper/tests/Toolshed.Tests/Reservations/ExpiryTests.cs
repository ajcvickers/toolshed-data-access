using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

/// <summary>RES-8 and FEE-2. Today starts at 2030-03-01; tests only move the clock forwards.</summary>
public class ExpiryTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _member = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _member = await app.CreateMemberAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static DateTime At(int day, int hour = 0, int minute = 0, int second = 0) => new(2030, 3, day, hour, minute, second, DateTimeKind.Utc);

    private async Task<string> StatusAsync(string reservationId) =>
        (await (await app.Admin().GetAsync($"/reservations/{reservationId}")).ReadJsonAsync()).GetProperty("status").GetString()!;

    private async Task<long> BalanceAsync(TestMember member) =>
        (await (await app.Admin().GetAsync($"/members/{member.Id}")).ReadJsonAsync()).GetProperty("balanceCents").GetInt64();

    [Fact]
    public async Task A_reservation_stays_reserved_through_its_start_date()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 300);
        var id = await app.ReserveAsync(_member, tool.Id, "2030-03-02", "2030-03-04");

        await app.SetClockAsync(At(2, 23, 59, 59));

        Assert.Equal("reserved", await StatusAsync(id));
        Assert.Equal(0, await BalanceAsync(_member));
    }

    [Fact]
    public async Task After_its_start_date_it_expires_and_posts_one_no_show_fee()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 300);
        var id = await app.ReserveAsync(_member, tool.Id, "2030-03-02", "2030-03-04");

        await app.SetClockAsync(At(3));

        Assert.Equal("expired", await StatusAsync(id));
        Assert.Equal(300, await BalanceAsync(_member));
        Assert.Equal(300, await BalanceAsync(_member));
    }

    [Fact]
    public async Task Parallel_reads_post_the_fee_once()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 250);
        await app.ReserveAsync(_member, tool.Id, "2030-03-02", "2030-03-04");
        await app.SetClockAsync(At(5));

        var balances = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => BalanceAsync(_member)));

        Assert.All(balances, balance => Assert.Equal(250, balance));
        Assert.Equal(250, await BalanceAsync(_member));
    }

    [Fact]
    public async Task The_member_sees_the_fee_on_their_own_record()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 120);
        await app.ReserveAsync(_member, tool.Id, "2030-03-02", "2030-03-03");
        await app.SetClockAsync(At(4));

        var me = await (await app.As(_member).GetAsync("/members/me")).ReadJsonAsync();

        Assert.Equal(120, me.GetProperty("balanceCents").GetInt64());
    }

    [Fact]
    public async Task A_zero_fee_no_show_posts_nothing()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 0);
        var id = await app.ReserveAsync(_member, tool.Id, "2030-03-02", "2030-03-03");

        await app.SetClockAsync(At(3));

        Assert.Equal("expired", await StatusAsync(id));
        Assert.Equal(0, await BalanceAsync(_member));
    }

    [Fact]
    public async Task A_balance_over_the_limit_blocks_new_reservations()
    {
        var expensive = await app.CreateToolAsync(dailyFeeCents: 5001);
        await app.ReserveAsync(_member, expensive.Id, "2030-03-02", "2030-03-03");
        await app.SetClockAsync(At(3));
        var tool = await app.CreateToolAsync();

        var response = await app.As(_member).PostAsJsonAsync("/reservations",
            new { toolId = tool.Id, startDate = "2030-03-05", endDate = "2030-03-06" });

        await response.ShouldBeProblemAsync(409, "balance-limit-exceeded");
    }

    [Fact]
    public async Task A_balance_of_exactly_the_limit_is_allowed()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 5000);
        await app.ReserveAsync(_member, tool.Id, "2030-03-02", "2030-03-03");
        await app.SetClockAsync(At(3));

        await app.ReserveAsync(_member, tool.Id, "2030-03-05", "2030-03-06");
    }

    [Fact]
    public async Task An_expired_reservation_neither_blocks_the_tool_nor_counts_as_active()
    {
        var tools = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => app.CreateToolAsync(dailyFeeCents: 1)));
        foreach (var tool in tools) await app.ReserveAsync(_member, tool.Id, "2030-03-02", "2030-03-06");
        await app.SetClockAsync(At(3));
        var other = await app.CreateMemberAsync();

        await app.ReserveAsync(other, tools[0].Id, "2030-03-03", "2030-03-05");
        await app.ReserveAsync(_member, tools[1].Id, "2030-03-04", "2030-03-05");
    }
}
