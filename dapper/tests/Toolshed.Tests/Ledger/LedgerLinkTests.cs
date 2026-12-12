using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Ledger;

/// <summary>LED-2 link fields and postedAt of each charge, read through the statement (LED-6).</summary>
public class LedgerLinkTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;
    private string _reservedLoan = null!, _walkInLoan = null!, _freeLoan = null!, _reservationId = null!, _noShowReservationId = null!;
    private List<JsonElement> _entries = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync(); // 2030-03-01T09:00:00Z
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
        var drill = await app.CreateToolAsync(dailyFeeCents: 300);
        var saw = await app.CreateToolAsync(dailyFeeCents: 100);
        var hammer = await app.CreateToolAsync(dailyFeeCents: 50);
        _reservationId = await app.ReserveAsync(_member, drill.Id, "2030-03-01", "2030-03-03");
        _reservedLoan = await app.CheckOutAsync(_staff, _reservationId);
        _walkInLoan = await app.WalkInAsync(_staff, saw.Id, _member.Id, "2030-03-02");
        Assert.Equal(200, (int)(await app.As(_staff).PostAsJsonAsync($"/loans/{_walkInLoan}/return", new { condition = "good" })).StatusCode);
        _noShowReservationId = await app.ReserveAsync(_member, hammer.Id, "2030-03-02", "2030-03-03");
        _freeLoan = await app.WalkInAsync(_staff, (await app.CreateToolAsync(dailyFeeCents: 0)).Id, _member.Id, "2030-03-02");
        await app.SetClockAsync(new DateTime(2030, 3, 4, 10, 0, 0, DateTimeKind.Utc));
        var returned = await app.As(_staff).PostAsJsonAsync($"/loans/{_reservedLoan}/return", new { condition = "good" });
        Assert.Equal(200, (int)returned.StatusCode);
        Assert.Equal(200, (int)(await app.As(_staff).PostAsJsonAsync($"/loans/{_freeLoan}/return", new { condition = "good" })).StatusCode);
        var paid = await app.As(_staff).PostAsJsonAsync($"/members/{_member.Id}/payments", new { amountCents = 50 });
        Assert.Equal(201, (int)paid.StatusCode);

        var statement = await (await app.As(_member).GetAsync($"/members/{_member.Id}/statement?from=2030-03-01&to=2030-03-04")).ReadJsonAsync();
        _entries = statement.GetProperty("entries").EnumerateArray().ToList();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static string? Text(JsonElement entry, string name) =>
        entry.GetProperty(name).ValueKind == JsonValueKind.Null ? null : entry.GetProperty(name).GetString();

    private JsonElement Single(string type, string? loanId = null) =>
        Assert.Single(_entries, e => Text(e, "type") == type && (loanId is null || Text(e, "loanId") == loanId));

    [Fact]
    public void A_rental_fee_from_a_reservation_links_the_loan_and_reservation()
    {
        var fee = Single("rental-fee", _reservedLoan);

        Assert.Equal(600, fee.GetProperty("amountCents").GetInt64());
        Assert.Equal(_reservationId, Text(fee, "reservationId"));
        Assert.Null(Text(fee, "waivesEntryId"));
        Assert.Equal(_member.Id, Text(fee, "memberId"));
        Assert.StartsWith("2030-03-01T09:00:", Text(fee, "postedAt"));
    }

    [Fact]
    public void A_walk_in_rental_fee_has_no_reservation()
    {
        var fee = Single("rental-fee", _walkInLoan);

        Assert.Equal(100, fee.GetProperty("amountCents").GetInt64());
        Assert.Null(Text(fee, "reservationId"));
    }

    [Fact]
    public void A_late_fee_links_the_loan_and_its_reservation_at_return_time()
    {
        var fee = Single("late-fee");

        Assert.Equal(600, fee.GetProperty("amountCents").GetInt64()); // 2 × 300 × 1 day
        Assert.Equal(_reservedLoan, Text(fee, "loanId"));
        Assert.Equal(_reservationId, Text(fee, "reservationId"));
        Assert.StartsWith("2030-03-04T10:00:", Text(fee, "postedAt"));
    }

    [Fact]
    public void A_no_show_fee_links_only_the_reservation_at_midnight_after_the_start_date()
    {
        var fee = Single("no-show-fee");

        Assert.Equal(50, fee.GetProperty("amountCents").GetInt64());
        Assert.Equal(_noShowReservationId, Text(fee, "reservationId"));
        Assert.Null(Text(fee, "loanId"));
        Assert.Equal("2030-03-03T00:00:00Z", Text(fee, "postedAt"));
    }

    [Fact]
    public void A_payment_has_no_links()
    {
        var payment = Single("payment");

        Assert.Equal(-50, payment.GetProperty("amountCents").GetInt64());
        Assert.Null(Text(payment, "loanId"));
        Assert.Null(Text(payment, "reservationId"));
        Assert.Null(Text(payment, "waivesEntryId"));
        Assert.StartsWith("2030-03-04T10:00:", Text(payment, "postedAt"));
    }

    [Fact]
    public void Zero_charges_are_not_posted()
    {
        Assert.DoesNotContain(_entries, e => Text(e, "loanId") == _freeLoan); // neither the rental nor the late fee (FEE-2)
        Assert.Equal(5, _entries.Count);
    }
}
