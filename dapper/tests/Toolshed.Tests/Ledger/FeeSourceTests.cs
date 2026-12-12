using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Ledger;

/// <summary>FEE-1 (fees use the fee fixed at booking or checkout), FEE-2 for no-shows, and LED-6 ordering. Today is 2030-03-01.</summary>
public class FeeSourceTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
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

    private static Task SetDateAsync(ToolshedApp app, int day, int hour = 9) =>
        app.SetClockAsync(new DateTime(2030, 3, day, hour, 0, 0, DateTimeKind.Utc));

    private async Task<List<JsonElement>> EntriesAsync(string from = "2030-03-01", string to = "2030-03-31") =>
        (await (await app.Admin().GetAsync($"/members/{_member.Id}/statement?from={from}&to={to}")).ReadJsonAsync())
            .GetProperty("entries").EnumerateArray().ToList();

    [Fact]
    public async Task A_no_show_fee_uses_the_fee_the_reservation_was_made_at()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 300);
        await app.ReserveAsync(_member, tool.Id, "2030-03-02", "2030-03-04");
        await app.PatchToolAsync(tool.Id, """{"dailyFeeCents":500}""");

        await SetDateAsync(app, 3);

        var fee = Assert.Single(await EntriesAsync());
        Assert.Equal("no-show-fee", fee.GetProperty("type").GetString());
        Assert.Equal(300, fee.GetProperty("amountCents").GetInt64());
    }

    [Fact]
    public async Task A_late_fee_uses_the_fee_the_walk_in_was_made_at()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 300);
        var loanId = await app.WalkInAsync(_staff, tool.Id, _member.Id, "2030-03-03");
        await app.PatchToolAsync(tool.Id, """{"dailyFeeCents":500}""");
        await SetDateAsync(app, 5);

        var response = await app.As(_staff).PostAsJsonAsync($"/loans/{loanId}/return", new { condition = "good" });

        Assert.Equal(200, (int)response.StatusCode);
        var late = Assert.Single(await EntriesAsync(), e => e.GetProperty("type").GetString() == "late-fee");
        Assert.Equal(2 * 300 * 2, late.GetProperty("amountCents").GetInt64());
    }

    [Fact]
    public async Task Fees_for_a_checked_out_reservation_use_the_fee_it_was_made_at()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 300);
        var reservationId = await app.ReserveAsync(_member, tool.Id, "2030-03-01", "2030-03-03");
        await app.PatchToolAsync(tool.Id, """{"dailyFeeCents":500}""");
        var loanId = await app.CheckOutAsync(_staff, reservationId);
        await SetDateAsync(app, 4);

        await app.As(_staff).PostAsJsonAsync($"/loans/{loanId}/return", new { condition = "good" });

        var entries = await EntriesAsync();
        Assert.Equal(2 * 300, Assert.Single(entries, e => e.GetProperty("type").GetString() == "rental-fee").GetProperty("amountCents").GetInt64());
        Assert.Equal(2 * 300 * 1, Assert.Single(entries, e => e.GetProperty("type").GetString() == "late-fee").GetProperty("amountCents").GetInt64());
    }

    [Fact]
    public async Task A_no_show_of_a_free_tool_posts_no_entry()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 0);
        var reservationId = await app.ReserveAsync(_member, tool.Id, "2030-03-02", "2030-03-03");

        await SetDateAsync(app, 3);

        var reservation = await (await app.Admin().GetAsync($"/reservations/{reservationId}")).ReadJsonAsync();
        Assert.Equal("expired", reservation.GetProperty("status").GetString());
        Assert.Empty(await EntriesAsync());
    }

    [Fact]
    public async Task A_statement_orders_by_posted_at_not_by_id()
    {
        // The payment is created first (so it has the earlier id) but is posted later than the no-show fee.
        await SetDateAsync(app, 10);
        Assert.Equal(201, (int)(await app.As(_staff).PostAsJsonAsync($"/members/{_member.Id}/payments", new { amountCents = 100 })).StatusCode);
        await SetDateAsync(app, 1);
        await app.ReserveAsync(_member, (await app.CreateToolAsync(dailyFeeCents: 300)).Id, "2030-03-02", "2030-03-03");
        await SetDateAsync(app, 5);

        var entries = await EntriesAsync("2030-03-01", "2030-03-10");

        Assert.Equal(["no-show-fee", "payment"], entries.Select(e => e.GetProperty("type").GetString()));
        Assert.Equal([300L, 200L], entries.Select(e => e.GetProperty("balanceAfterCents").GetInt64()));
    }
}
