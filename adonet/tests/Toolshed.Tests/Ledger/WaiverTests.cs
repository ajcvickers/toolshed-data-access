using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Ledger;

public class WaiverTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private Task<HttpResponseMessage> WaiveAsync(string entryId, string key = ApiClient.AdminKey) =>
        Api.PostAsync($"/ledger-entries/{entryId}/waive", key);

    /// <summary>A late fee on a returned walk-in loan; returns (entryId, loanId, memberId).</summary>
    private async Task<(string EntryId, string LoanId, string MemberId)> LateFeeAsync(string? memberId = null)
    {
        var (loanId, _, member) = await NewLoanAsync(days: 1, fee: 300, memberId: memberId);
        await MoveClockAsync("2030-03-04T09:00:00Z");
        await ApiClient.ExpectAsync(await ReturnAsync(loanId), 200);
        return (await EntryIdAsync(member, "late-fee"), loanId, member);
    }

    [Fact]
    public async Task LED5_waiving_a_late_fee_posts_a_negated_waiver_copying_links()
    {
        var (entryId, loanId, memberId) = await LateFeeAsync();
        var before = await BalanceAsync(memberId);

        var response = await WaiveAsync(entryId);

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Null(response.Headers.Location);
        var waiver = await ApiClient.JsonAsync(response);
        Assert.Equal("waiver", Str(waiver, "type"));
        Assert.Equal(-1200, waiver.GetProperty("amountCents").GetInt64());
        Assert.Equal(memberId, Str(waiver, "memberId"));
        Assert.Equal(loanId, Str(waiver, "loanId"));
        Assert.Null(Str(waiver, "reservationId"));
        Assert.Equal(entryId, Str(waiver, "waivesEntryId"));
        Assert.Equal("2030-03-04T09:00", Str(waiver, "postedAt")![..16]);
        Assert.Equal(before - 1200, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task LED5_waiving_a_no_show_fee_copies_the_reservation()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var reservationId = ApiClient.Id(await Api.ReserveAsync(key, await ToolAsync(), Day(1), Day(2)));
        await MoveClockAsync("2030-03-03T00:00:00Z");
        await Api.GetAsync("/members/me", key);

        var waiver = await ApiClient.JsonAsync(await WaiveAsync(await EntryIdAsync(memberId, "no-show-fee")));

        Assert.Equal(reservationId, Str(waiver, "reservationId"));
        Assert.Null(Str(waiver, "loanId"));
        Assert.Equal(0, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task LED5_other_types_and_second_waive_are_invalid_state()
    {
        var (entryId, _, memberId) = await LateFeeAsync();
        await Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, new { amountCents = 5 });
        var waiverId = ApiClient.Id(await ApiClient.JsonAsync(await WaiveAsync(entryId)));

        await Problem.AssertAsync(await WaiveAsync(entryId), 409, "invalid-state");
        await Problem.AssertAsync(await WaiveAsync(waiverId), 409, "invalid-state");
        await Problem.AssertAsync(await WaiveAsync(await EntryIdAsync(memberId, "rental-fee")), 409, "invalid-state");
        await Problem.AssertAsync(await WaiveAsync(await EntryIdAsync(memberId, "payment")), 409, "invalid-state");
    }

    [Fact]
    public async Task LED5_concurrent_waives_one_wins()
    {
        var (entryId, _, memberId) = await LateFeeAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => WaiveAsync(entryId)));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 201))
            await Problem.AssertAsync(r, 409, "invalid-state");
        Assert.Single(await EntriesAsync(memberId, "waiver"));
    }

    [Fact]
    public async Task LED5_member_waiving_own_entry_is_403_others_404()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var (otherLoanId, _, otherId) = await NewLoanAsync(days: 1);
        var (ownEntry, _, _) = await LateFeeAsync(memberId);
        await ApiClient.ExpectAsync(await ReturnAsync(otherLoanId), 200);
        var otherEntry = await EntryIdAsync(otherId, "late-fee");

        await Problem.AssertAsync(await WaiveAsync(ownEntry, key), 403, "forbidden");
        await Problem.AssertAsync(await WaiveAsync(otherEntry, key), 404, "not-found");
        await Problem.AssertAsync(await WaiveAsync("missing"), 404, "not-found");
    }
}
