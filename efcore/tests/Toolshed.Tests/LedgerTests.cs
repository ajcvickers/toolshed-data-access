using System.Text.Json;
using Toolshed.Tests.Support;

namespace Toolshed.Tests;

public class LedgerTests(ApiFixture fixture) : ApiTest(fixture)
{
    private async Task<(string MemberId, string LoanId, string LateFeeId)> LateFeeAsync()
    {
        var m = await Api.NewMemberAsync();
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-04");
        await Api.SetClockAsync("2026-03-07T09:00:00Z");
        await Api.Return(loanId);
        var late = (await Api.EntriesAsync(m.Id)).Single(e => e.GetProperty("type").GetString() == "late-fee");
        return (m.Id, loanId, late.GetProperty("id").GetString()!);
    }

    [Fact]
    public async Task LED_4_payment()
    {
        var m = await Api.NewMemberAsync();
        var s = await Api.NewMemberAsync("staff");
        var r = await Api.Pay(m.Id, 500, key: s.Key);
        Assert.Equal(201, r.Status);
        Assert.Null(r.Location);
        Assert.Equal("payment", r.Str("type"));
        Assert.Equal(-500, r.Long("amountCents"));
        Assert.Equal(m.Id, r.Str("memberId"));
        Assert.Equal("2026-03-01T10:00:00Z", r.Str("postedAt"));
        foreach (var link in new[] { "loanId", "reservationId", "waivesEntryId" })
            Assert.Equal(JsonValueKind.Null, r.Json.GetProperty(link).ValueKind);
        Assert.Equal(-500, await Api.BalanceAsync(m.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10000001)]
    [InlineData(1.5)]
    [InlineData("5")]
    public async Task LED_4_amount_rules(object amount)
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal(["amountCents"], (await Api.Pay(m.Id, amount)).ErrorKeys);
    }

    [Fact]
    public async Task LED_4_amount_required_and_limits()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal(["amountCents"], (await Api.Post($"/members/{m.Id}/payments", new { })).ErrorKeys);
        Assert.Equal(201, (await Api.Pay(m.Id, 10000000)).Status);
        Assert.Equal(201, (await Api.Pay(m.Id, 1)).Status);
    }

    [Fact]
    public async Task LED_4_member_own_403_other_404()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Pay(m.Id, 5, key: m.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Pay(other.Id, 5, key: m.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Pay("nope", 5)).ProblemType);
    }

    [Theory]
    [InlineData("1e7", 201)]
    [InlineData("10000000.0", 201)]
    [InlineData("0.5e1", 201)]
    [InlineData("-1", 400)]
    [InlineData("9007199254740993", 400)]
    [InlineData("1e300", 400)]
    [InlineData("1.0000001e7", 400)]
    [InlineData("true", 400)]
    [InlineData("null", 400)]
    public async Task LED_4_payment_amount_forms(string literal, int expected)
    {
        var m = await Api.NewMemberAsync();
        var r = await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", "{\"amountCents\":" + literal + "}", ApiFixture.AdminKey);
        Assert.True(expected == r.Status, $"{literal}: {r}");
        if (expected == 400) Assert.Equal(["amountCents"], r.ErrorKeys);
    }

    [Fact]
    public async Task LED_5_waive_late_fee_once()
    {
        var (memberId, loanId, lateId) = await LateFeeAsync();
        var r = await Api.Post($"/ledger-entries/{lateId}/waive");
        Assert.Equal(201, r.Status);
        Assert.Null(r.Location);
        Assert.Equal("waiver", r.Str("type"));
        Assert.Equal(-1800, r.Long("amountCents"));
        Assert.Equal(memberId, r.Str("memberId"));
        Assert.Equal(loanId, r.Str("loanId"));
        Assert.Equal(JsonValueKind.Null, r.Json.GetProperty("reservationId").ValueKind);
        Assert.Equal(lateId, r.Str("waivesEntryId"));
        Assert.Equal("2026-03-07T09:00:00Z", r.Str("postedAt"));
        Assert.Equal(900, await Api.BalanceAsync(memberId));
        Assert.Equal("invalid-state", (await Api.Post($"/ledger-entries/{lateId}/waive")).ProblemType);
    }

    [Fact]
    public async Task LED_5_waive_no_show_copies_links()
    {
        var m = await Api.NewMemberAsync();
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-04", m.Key);
        await Api.SetClockAsync("2026-03-03T00:00:00Z");
        var noShow = (await Api.EntriesAsync(m.Id)).Single();
        var r = await Api.Post($"/ledger-entries/{noShow.GetProperty("id").GetString()}/waive");
        Assert.Equal(reservationId, r.Str("reservationId"));
        Assert.Equal(JsonValueKind.Null, r.Json.GetProperty("loanId").ValueKind);
        Assert.Equal(0, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task LED_5_cannot_waive_rental_payment_or_waiver()
    {
        var (memberId, _, lateId) = await LateFeeAsync();
        var rental = (await Api.EntriesAsync(memberId)).Single(e => e.GetProperty("type").GetString() == "rental-fee");
        Assert.Equal("invalid-state", (await Api.Post($"/ledger-entries/{rental.GetProperty("id").GetString()}/waive")).ProblemType);
        var payment = await Api.Pay(memberId, 100);
        Assert.Equal("invalid-state", (await Api.Post($"/ledger-entries/{payment.Str("id")}/waive")).ProblemType);
        var waiver = await Api.Post($"/ledger-entries/{lateId}/waive");
        Assert.Equal("invalid-state", (await Api.Post($"/ledger-entries/{waiver.Str("id")}/waive")).ProblemType);
    }

    [Fact]
    public async Task LED_5_concurrent_waives_one_wins()
    {
        var (memberId, _, lateId) = await LateFeeAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Api.Post($"/ledger-entries/{lateId}/waive")));
        Assert.Single(results, r => r.Status == 201);
        Assert.All(results.Where(r => r.Status != 201), r => Assert.Equal("invalid-state", r.ProblemType));
        Assert.Equal(900, await Api.BalanceAsync(memberId));
    }

    [Fact]
    public async Task LED_5_member_own_403_other_404()
    {
        var (memberId, _, lateId) = await LateFeeAsync();
        var key = (await Api.Post($"/members/{memberId}/api-key")).Str("apiKey");
        var other = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Post($"/ledger-entries/{lateId}/waive", key: key)).ProblemType);
        Assert.Equal("not-found", (await Api.Post($"/ledger-entries/{lateId}/waive", key: other.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Post("/ledger-entries/nope/waive")).ProblemType);
    }

    [Fact]
    public async Task LED_5_suspended_staff_waive()
    {
        var m = await Api.NewMemberAsync();
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-03", m.Key);
        var s = await Api.NewMemberAsync("staff");
        await Api.SuspendAsync(s.Id);
        await Api.SetClockAsync("2026-03-03T00:00:00Z");
        var fee = (await Api.EntriesAsync(m.Id)).Single();
        Assert.Equal("member-suspended", (await Api.Post($"/ledger-entries/{fee.GetProperty("id").GetString()}/waive", key: s.Key)).ProblemType);
        Assert.Equal(201, (await Api.Post($"/ledger-entries/{fee.GetProperty("id").GetString()}/waive")).Status);
        Assert.Equal("invalid-state", (await Api.Post($"/ledger-entries/{fee.GetProperty("id").GetString()}/waive")).ProblemType);
    }

    [Fact]
    public async Task LED_5_waive_late_fee_of_reservation_loan_copies_reservation()
    {
        var m = await Api.NewMemberAsync();
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-01", "2026-03-03", m.Key);
        var loanId = await Api.CheckoutOk(reservationId);
        await Api.SetClockAsync("2026-03-05T12:00:00Z");
        await Api.Return(loanId);
        var late = (await Api.EntriesAsync(m.Id)).Single(e => e.GetProperty("type").GetString() == "late-fee");
        Assert.Equal(1200, late.GetProperty("amountCents").GetInt64());
        var w = await Api.Post($"/ledger-entries/{late.GetProperty("id").GetString()}/waive", new { junk = 1 });
        Assert.Equal(201, w.Status);
        Assert.Equal(reservationId, w.Str("reservationId"));
        Assert.Equal(loanId, w.Str("loanId"));
        Assert.Equal(-1200, w.Long("amountCents"));
    }

    [Fact]
    public async Task LED_2_charge_links()
    {
        var m = await Api.NewMemberAsync();
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-01", "2026-03-03", m.Key);
        var loanId = await Api.CheckoutOk(reservationId);
        await Api.SetClockAsync("2026-03-04T12:00:00Z");
        await Api.Return(loanId);
        var entries = await Api.EntriesAsync(m.Id);
        Assert.Equal(["rental-fee", "late-fee"], entries.Select(e => e.GetProperty("type").GetString()));
        Assert.All(entries, e =>
        {
            Assert.Equal(loanId, e.GetProperty("loanId").GetString());
            Assert.Equal(reservationId, e.GetProperty("reservationId").GetString());
            Assert.Equal(m.Id, e.GetProperty("memberId").GetString());
        });
        Assert.Equal("2026-03-01T10:00:00Z", entries[0].GetProperty("postedAt").GetString());
        Assert.Equal(600, entries[0].GetProperty("amountCents").GetInt64());
        Assert.Equal("2026-03-04T12:00:00Z", entries[1].GetProperty("postedAt").GetString());
        Assert.Equal(600, entries[1].GetProperty("amountCents").GetInt64());
    }

    [Fact]
    public async Task LED_3_balance_can_go_negative()
    {
        var m = await Api.NewMemberAsync();
        await Api.Pay(m.Id, 1000);
        Assert.Equal(-1000, await Api.BalanceAsync(m.Id));
        Assert.Equal(-1000, (await Api.Get("/members?limit=100")).Items.Single(i => i.GetProperty("id").GetString() == m.Id).GetProperty("balanceCents").GetInt64());
    }

    [Fact]
    public async Task LED_3_balance_everywhere()
    {
        var m = await Api.NewMemberAsync();
        await Api.Pay(m.Id, 42);
        var etag = (await Api.Get($"/members/{m.Id}")).ETag;
        Assert.Equal(m.ETag, etag); // balance change must not change the ETag
        var p = await Api.Patch($"/members/{m.Id}", new { displayName = "Q" }, ifMatch: etag);
        Assert.Equal(-42, p.Long("balanceCents"));
        Assert.Equal(-42, (await Api.Get("/members/me", key: m.Key)).Long("balanceCents"));
    }

    [Fact]
    public async Task LED_6_statement()
    {
        var m = await Api.NewMemberAsync();
        await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-04"); // rental 900 on 03-01
        await Api.SetClockAsync("2026-03-05T08:00:00Z");
        var payment = await Api.Pay(m.Id, 500);

        var r = await Api.Statement(m.Id, "2026-03-02", "2026-03-05", key: m.Key);
        Assert.Equal(200, r.Status);
        Assert.Equal(900, r.Long("openingBalanceCents"));
        var entries = r.Json.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Single(entries);
        Assert.Equal(payment.Str("id"), entries[0].GetProperty("id").GetString());
        Assert.Equal("payment", entries[0].GetProperty("type").GetString());
        Assert.Equal(400, entries[0].GetProperty("balanceAfterCents").GetInt64());
        Assert.Equal(400, r.Long("closingBalanceCents"));

        var empty = await Api.Statement(m.Id, "2026-03-06", "2026-03-06");
        Assert.Equal(0, empty.Json.GetProperty("entries").GetArrayLength());
        Assert.Equal(400, empty.Long("openingBalanceCents"));
        Assert.Equal(400, empty.Long("closingBalanceCents"));

        var before = await Api.Statement(m.Id, "2026-02-01", "2026-02-28");
        Assert.Equal(0, before.Long("closingBalanceCents"));
    }

    [Fact]
    public async Task LED_6_statement_range_rules_and_visibility()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        Assert.Equal(["to"], (await Api.Statement(m.Id, "2026-03-05", "2026-03-04")).ErrorKeys);
        Assert.Equal(["to"], (await Api.Statement(m.Id, "2026-01-01", "2027-01-03")).ErrorKeys);
        Assert.Equal(200, (await Api.Statement(m.Id, "2026-01-01", "2027-01-02")).Status);
        Assert.Equal(200, (await Api.Statement(m.Id, "2026-03-05", "2026-03-05")).Status);
        Assert.Equal(["from"], (await Api.Get($"/members/{m.Id}/statement?to=2026-03-05")).ErrorKeys);
        Assert.Equal("not-found", (await Api.Statement(other.Id, key: m.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Statement("nope")).ProblemType);
    }

    [Fact]
    public async Task LED_6_statement_sorted_postedAt_then_id()
    {
        var m = await Api.NewMemberAsync();
        for (var i = 0; i < 4; i++) await Api.Pay(m.Id, 10);
        await Api.SetClockAsync("2026-03-01T11:00:00Z");
        await Api.Pay(m.Id, 10);
        var entries = await Api.EntriesAsync(m.Id);
        var firstFour = entries.Take(4).Select(e => e.GetProperty("id").GetString()!).ToList();
        Assert.Equal(firstFour.Order(StringComparer.Ordinal), firstFour);
        Assert.Equal([-10L, -20, -30, -40, -50], entries.Select(e => e.GetProperty("balanceAfterCents").GetInt64()));
    }

    [Fact]
    public async Task LED_6_statement_day_boundaries()
    {
        var m = await Api.NewMemberAsync();
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-02", "2026-03-04", m.Key);
        await Api.SetClockAsync("2026-03-05T00:00:00Z"); // no-show posted 2026-03-03T00:00:00Z
        var d2 = await Api.Statement(m.Id, "2026-03-02", "2026-03-02");
        Assert.Equal(0, d2.Json.GetProperty("entries").GetArrayLength());
        Assert.Equal(0, d2.Long("closingBalanceCents"));
        var d3 = await Api.Statement(m.Id, "2026-03-03", "2026-03-03");
        Assert.Equal(1, d3.Json.GetProperty("entries").GetArrayLength());
        Assert.Equal(0, d3.Long("openingBalanceCents"));
        Assert.Equal(300, d3.Long("closingBalanceCents"));
        var d4 = await Api.Statement(m.Id, "2026-03-04", "2026-03-04");
        Assert.Equal(300, d4.Long("openingBalanceCents"));
        Assert.Equal(0, d4.Json.GetProperty("entries").GetArrayLength());
    }

    [Fact]
    public async Task LED_6_statement_extreme_dates()
    {
        var m = await Api.NewMemberAsync();
        await Api.Pay(m.Id, 5);
        var a = await Api.Statement(m.Id, "0001-01-01", "0001-12-31");
        Assert.True(a.Status == 200, a.ToString());
        Assert.Equal(0, a.Long("openingBalanceCents"));
        var b = await Api.Statement(m.Id, "9999-12-29", "9999-12-30");
        Assert.True(b.Status == 200, b.ToString());
        Assert.Equal(-5, b.Long("openingBalanceCents"));
        Assert.Equal(["from", "to"], (await Api.Get($"/members/{m.Id}/statement?from=0000-01-01&to=2026-02-30")).ErrorKeys);
        Assert.Equal(["from", "to"], (await Api.Get($"/members/{m.Id}/statement?from=2026-01-01&from=2026-01-01&to=")).ErrorKeys);
    }

    [Fact]
    public async Task FEE_1_no_show_and_late_fees_use_the_reservation_fee()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var t2 = await Api.NewToolAsync();
        var r1 = await Api.ReserveOk(t.Id, "2026-03-01", "2026-03-03", m.Key);
        var r2 = await Api.ReserveOk(t2.Id, "2026-03-02", "2026-03-03", m.Key);
        await Api.Patch($"/tools/{t.Id}", new { dailyFeeCents = 1000 }, ifMatch: t.ETag);
        await Api.Patch($"/tools/{t2.Id}", new { dailyFeeCents = 7000 }, ifMatch: t2.ETag);
        var loanId = await Api.CheckoutOk(r1);
        await Api.SetClockAsync("2026-03-04T08:00:00Z");
        await Api.Return(loanId);
        var entries = await Api.EntriesAsync(m.Id);
        Assert.Equal(600, entries.Single(e => e.GetProperty("type").GetString() == "rental-fee").GetProperty("amountCents").GetInt64());
        Assert.Equal(600, entries.Single(e => e.GetProperty("type").GetString() == "late-fee").GetProperty("amountCents").GetInt64());
        Assert.Equal(300, entries.Single(e => e.GetProperty("type").GetString() == "no-show-fee").GetProperty("amountCents").GetInt64());
        _ = r2;
    }

    [Fact]
    public async Task FEE_1_fee_frozen_at_reservation()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var reservationId = await Api.ReserveOk(t.Id, "2026-03-01", "2026-03-03", m.Key);
        await Api.Patch($"/tools/{t.Id}", new { dailyFeeCents = 1000 }, ifMatch: t.ETag);
        var loanId = await Api.CheckoutOk(reservationId);
        Assert.Equal(300, (await Api.Get($"/loans/{loanId}")).Long("dailyFeeCents"));
        Assert.Equal(600, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task FEE_2_zero_late_fee_not_posted()
    {
        var m = await Api.NewMemberAsync();
        var loanId = await Api.WalkInOk((await Api.NewToolAsync(new { dailyFeeCents = 0 })).Id, m.Id, "2026-03-02");
        await Api.SetClockAsync("2026-03-09T08:00:00Z");
        Assert.Equal(200, (await Api.Return(loanId)).Status);
        Assert.Empty(await Api.EntriesAsync(m.Id));
    }

    [Fact]
    public async Task FEE_2_zero_rental_not_posted()
    {
        var m = await Api.NewMemberAsync();
        await Api.WalkInOk((await Api.NewToolAsync(new { dailyFeeCents = 0 })).Id, m.Id, "2026-03-03");
        Assert.Equal(0, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task LED_1_entries_are_never_changed_or_deleted()
    {
        var m = await Api.NewMemberAsync();
        var loan = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-02");
        await Api.SetClockAsync("2026-03-04T10:00:00Z");
        await Api.Return(loan);
        var before = (await Api.EntriesAsync(m.Id)).Select(e => e.GetRawText()).ToList();
        var lateFee = (await Api.EntriesAsync(m.Id)).Single(e => e.GetProperty("type").GetString() == "late-fee");
        Assert.Equal(201, (await Api.Post($"/ledger-entries/{lateFee.GetProperty("id").GetString()}/waive")).Status);
        await Api.Pay(m.Id, 100);

        var after = (await Api.EntriesAsync(m.Id)).Select(e => e.GetRawText()).ToList();
        Assert.Equal(before, after.Take(before.Count)); // the waiver and payment are new entries; old ones are as they were
        Assert.Equal(before.Count + 2, after.Count);
    }

    [Fact]
    public async Task LED_6_statement_includes_the_last_second_of_to_and_excludes_midnight_after()
    {
        var m = await Api.NewMemberAsync();
        await Api.SetClockAsync("2026-03-05T23:59:59Z");
        var last = await Api.Pay(m.Id, 10);
        Assert.Equal("2026-03-05T23:59:59Z", last.Str("postedAt"));
        await Api.SetClockAsync("2026-03-06T00:00:00Z");
        var next = await Api.Pay(m.Id, 20);
        Assert.Equal("2026-03-06T00:00:00Z", next.Str("postedAt"));

        foreach (var from in new[] { "2026-03-05", "2026-03-01" })
        {
            var s = await Api.Statement(m.Id, from, "2026-03-05");
            Assert.Equal([last.Str("id")], s.Json.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("id").GetString()));
            Assert.Equal(0, s.Long("openingBalanceCents"));
            Assert.Equal(-10, s.Long("closingBalanceCents"));
        }
        var after = await Api.Statement(m.Id, "2026-03-06", "2026-03-06");
        Assert.Equal([next.Str("id")], after.Json.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("id").GetString()));
        Assert.Equal(-10, after.Long("openingBalanceCents"));
        Assert.Equal(-30, after.Long("closingBalanceCents"));
    }
}
