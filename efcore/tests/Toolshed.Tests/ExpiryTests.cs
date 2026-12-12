using Toolshed.Tests.Support;
using static Toolshed.Tests.Support.ApiHelpers;

namespace Toolshed.Tests;

public class ExpiryTests(ApiFixture fixture) : ApiTest(fixture)
{
    // The clock starts at 2026-03-01T10:00:00Z, so today is 2026-03-01.

    [Fact]
    public async Task RES_8_expiry_posts_no_show_fee_once()
    {
        var m = await Api.NewMemberAsync();
        var id = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-04", m.Key);
        await Api.SetClockAsync("2026-03-03T00:00:01Z");

        Assert.Equal("expired", (await Api.Get($"/reservations/{id}")).Str("status"));
        Assert.Equal("expired", (await Api.Get("/reservations", key: m.Key)).Items[0].GetProperty("status").GetString());
        Assert.Equal(300, await Api.BalanceAsync(m.Id));
        Assert.Equal(300, (await Api.Get("/members/me", key: m.Key)).Long("balanceCents"));
        var entry = (await Api.EntriesAsync(m.Id)).Single();
        Assert.Equal("no-show-fee", entry.GetProperty("type").GetString());
        Assert.Equal(300, entry.GetProperty("amountCents").GetInt64());
        Assert.Equal("2026-03-03T00:00:00Z", entry.GetProperty("postedAt").GetString());
        Assert.Equal(id, entry.GetProperty("reservationId").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, entry.GetProperty("loanId").ValueKind);
        Assert.Equal(m.Id, entry.GetProperty("memberId").GetString());
        await Api.SetClockAsync("2026-03-05T00:00:00Z");
        Assert.Equal(300, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task RES_8_not_expired_on_start_day()
    {
        var id = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-04");
        await Api.SetClockAsync("2026-03-02T23:59:00Z");
        Assert.Equal("reserved", (await Api.Get($"/reservations/{id}")).Str("status"));
    }

    [Fact]
    public async Task RES_8_zero_fee_posts_nothing()
    {
        var m = await Api.NewMemberAsync();
        var id = await Api.ReserveOk((await Api.NewToolAsync(new { dailyFeeCents = 0 })).Id, "2026-03-02", "2026-03-03", m.Key);
        await Api.SetClockAsync("2026-03-04T00:00:00Z");
        Assert.Equal("expired", (await Api.Get($"/reservations/{id}")).Str("status"));
        Assert.Equal(0, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task RES_8_concurrent_first_reads_post_once()
    {
        var m = await Api.NewMemberAsync();
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-04", m.Key);
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-04", m.Key);
        await Api.SetClockAsync("2026-03-03T00:00:00Z");
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Api.Get("/reservations", key: m.Key)));
        Assert.Equal(600, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task RES_8_expiry_survives_restart_once()
    {
        var m = await Api.NewMemberAsync();
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-04", m.Key);
        await Api.SetClockAsync("2026-03-03T00:00:00Z");
        Assert.Equal(300, await Api.BalanceAsync(m.Id));
        await Fixture.RestartAsync();
        Assert.Equal(300, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task RES_8_expired_frees_active_limit_and_tool()
    {
        var m = await Api.NewMemberAsync();
        var tool = await Api.NewToolAsync();
        await Api.ReserveOk(tool.Id, "2026-03-02", "2026-03-05", m.Key);
        for (var i = 0; i < 2; i++) await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-05", m.Key);
        Assert.Equal("active-limit-exceeded", (await Api.Reserve((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-03", m.Key)).ProblemType);
        await Api.SetClockAsync("2026-03-03T00:00:00Z");
        Assert.Equal(201, (await Api.Reserve(tool.Id, "2026-03-03", "2026-03-04", m.Key)).Status);
    }

    [Fact]
    public async Task RES_8_checked_out_reservation_never_expires_and_keeps_its_loan_after_return()
    {
        var m = await Api.NewMemberAsync();
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-01", "2026-03-03", m.Key);
        var loanId = await Api.CheckoutOk(reservationId);
        await Api.SetClockAsync("2026-03-10T10:00:00Z");
        Assert.Equal(200, (await Api.Return(loanId)).Status);
        var r = await Api.Get($"/reservations/{reservationId}");
        Assert.Equal("checked-out", r.Str("status"));
        Assert.Equal(loanId, r.Str("loanId"));
        Assert.DoesNotContain("no-show-fee", Types(await Api.EntriesAsync(m.Id)));
    }

    [Fact]
    public async Task RES_8_expired_reservation_cannot_be_checked_out_or_cancelled()
    {
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-01", "2026-03-03");
        await Api.SetClockAsync("2026-03-02T00:00:00Z");
        Assert.Equal("expired", (await Api.Get($"/reservations/{reservationId}")).Str("status"));
        Assert.Equal("invalid-state", (await Api.Post("/loans", new { reservationId })).ProblemType);
        Assert.Equal("invalid-state", (await Api.Post($"/reservations/{reservationId}/cancel")).ProblemType);
    }

    [Fact]
    public async Task RES_8_a_multi_day_jump_posts_each_no_show_on_its_own_day()
    {
        var m = await Api.NewMemberAsync();
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-03", m.Key);
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-04", "2026-03-05", m.Key);
        await Api.SetClockAsync("2026-03-10T10:00:00Z");
        var postedAt = (await Api.EntriesAsync(m.Id))
            .Where(e => e.GetProperty("type").GetString() == "no-show-fee")
            .Select(e => e.GetProperty("postedAt").GetString()!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["2026-03-03T00:00:00Z", "2026-03-05T00:00:00Z"], postedAt);
    }

    [Fact]
    public async Task RES_8_an_expired_reservation_no_longer_blocks_the_tool()
    {
        var t = await Api.NewToolAsync();
        await Api.ReserveOk(t.Id, "2026-03-02", "2026-03-06");
        await Api.SetClockAsync("2026-03-03T10:00:00Z");
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-03-03", "2026-03-05")).Status);
    }
}
