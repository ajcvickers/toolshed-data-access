using System.Globalization;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Ledger;

/// <summary>LED-2 as clients see it: postedAt and link fields of every entry type, through the statement.</summary>
public class LedgerLinkTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private async Task<List<JsonElement>> StatementAsync(string memberId) =>
        (await Api.GetJsonAsync($"/members/{memberId}/statement?from=2030-03-01&to=2030-03-31"))
            .GetProperty("entries").EnumerateArray().ToList();

    private static DateTimeOffset PostedAt(JsonElement entry) =>
        DateTimeOffset.Parse(Str(entry, "postedAt")!, CultureInfo.InvariantCulture);

    [Fact]
    public async Task LED2_charge_postedAt_is_the_time_of_checkout_and_of_return()
    {
        var (loanId, _, memberId) = await NewLoanAsync(days: 1, fee: 100);
        await MoveClockAsync("2030-03-03T15:30:00Z");
        await ApiClient.ExpectAsync(await ReturnAsync(loanId), 200);

        var entries = await StatementAsync(memberId);

        var rental = entries.Single(e => Str(e, "type") == "rental-fee");
        var late = entries.Single(e => Str(e, "type") == "late-fee");
        Assert.InRange(PostedAt(rental), DateTimeOffset.Parse("2030-03-01T10:00:00Z"), DateTimeOffset.Parse("2030-03-01T10:01:00Z"));
        Assert.InRange(PostedAt(late), DateTimeOffset.Parse("2030-03-03T15:30:00Z"), DateTimeOffset.Parse("2030-03-03T15:31:00Z"));
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", Str(late, "postedAt"));
    }

    [Fact]
    public async Task LED2_every_entry_type_carries_the_right_links()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var toolId = await ToolAsync(new { dailyFeeCents = 100 });
        var reservationId = ApiClient.Id(await Api.ReserveAsync(key, toolId, Day(0), Day(1)));
        var noShowReservation = ApiClient.Id(await Api.ReserveAsync(key, await ToolAsync(new { dailyFeeCents = 50 }), Day(1), Day(2)));
        var loanId = ApiClient.Id(await ApiClient.JsonAsync(await CheckoutAsync(reservationId)));
        await MoveClockAsync("2030-03-04T09:00:00Z");
        await ApiClient.ExpectAsync(await ReturnAsync(loanId), 200);
        var lateId = await EntryIdAsync(memberId, "late-fee");
        await ApiClient.ExpectAsync(await Api.PostAsync($"/ledger-entries/{lateId}/waive", ApiClient.AdminKey), 201);
        await ApiClient.ExpectAsync(await Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, new { amountCents = 10 }), 201);

        var links = (await StatementAsync(memberId)).ToDictionary(
            e => Str(e, "type")!,
            e => (Str(e, "loanId"), Str(e, "reservationId"), Str(e, "waivesEntryId"), Str(e, "memberId")));

        Assert.Equal((loanId, reservationId, null, memberId), links["rental-fee"]);
        Assert.Equal((loanId, reservationId, null, memberId), links["late-fee"]);
        Assert.Equal((loanId, reservationId, lateId, memberId), links["waiver"]);
        Assert.Equal((null, noShowReservation, null, memberId), links["no-show-fee"]);
        Assert.Equal(((string?)null, (string?)null, (string?)null, memberId), links["payment"]);
    }
}
