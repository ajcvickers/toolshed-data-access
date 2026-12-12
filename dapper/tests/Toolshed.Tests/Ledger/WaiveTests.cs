using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Ledger;

/// <summary>
/// LED-5. Today is 2030-03-04: a walk-in due 03-02 at 300/day was returned today (late fee 1200), a reservation for 03-02
/// was a no-show (fee 50), and a payment of 100 was made.
/// </summary>
public class WaiveTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;
    private string _loanId = null!, _reservationId = null!;
    private Dictionary<string, JsonElement> _entries = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
        _loanId = await app.WalkInAsync(_staff, (await app.CreateToolAsync(dailyFeeCents: 300)).Id, _member.Id, "2030-03-02");
        _reservationId = await app.ReserveAsync(_member, (await app.CreateToolAsync(dailyFeeCents: 50)).Id, "2030-03-02", "2030-03-03");
        await app.SetClockAsync(new DateTime(2030, 3, 4, 10, 0, 0, DateTimeKind.Utc));
        Assert.Equal(200, (int)(await app.As(_staff).PostAsJsonAsync($"/loans/{_loanId}/return", new { condition = "good" })).StatusCode);
        Assert.Equal(201, (int)(await app.As(_staff).PostAsJsonAsync($"/members/{_member.Id}/payments", new { amountCents = 100 })).StatusCode);
        _entries = (await EntriesAsync(_member)).ToDictionary(e => e.GetProperty("type").GetString()!);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<List<JsonElement>> EntriesAsync(TestMember member) =>
        (await (await app.Admin().GetAsync($"/members/{member.Id}/statement?from=2030-03-01&to=2030-03-04")).ReadJsonAsync())
            .GetProperty("entries").EnumerateArray().ToList();

    private string IdOf(string type) => _entries[type].GetProperty("id").GetString()!;

    private Task<HttpResponseMessage> WaiveAsync(string entryId, TestMember? caller = null) =>
        app.As(caller ?? _staff).PostAsync($"/ledger-entries/{entryId}/waive", null);

    [Fact]
    public async Task Staff_waive_a_late_fee()
    {
        var before = await app.BalanceOfAsync(_member.Id);

        var response = await WaiveAsync(IdOf("late-fee"));

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Null(response.Headers.Location);
        var waiver = await response.ReadJsonAsync();
        Assert.Equal("waiver", waiver.GetProperty("type").GetString());
        Assert.Equal(-1200, waiver.GetProperty("amountCents").GetInt64());
        Assert.Equal(_member.Id, waiver.GetProperty("memberId").GetString());
        Assert.Equal(_loanId, waiver.GetProperty("loanId").GetString());
        Assert.Equal(JsonValueKind.Null, waiver.GetProperty("reservationId").ValueKind);
        Assert.Equal(IdOf("late-fee"), waiver.GetProperty("waivesEntryId").GetString());
        Assert.StartsWith("2030-03-04T10:00:", waiver.GetProperty("postedAt").GetString());
        Assert.Equal(before - 1200, await app.BalanceOfAsync(_member.Id));
        Assert.Contains(await EntriesAsync(_member), e => e.GetProperty("id").GetString() == waiver.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Staff_waive_a_no_show_fee()
    {
        var waiver = await (await WaiveAsync(IdOf("no-show-fee"))).ReadJsonAsync();

        Assert.Equal(-50, waiver.GetProperty("amountCents").GetInt64());
        Assert.Equal(_reservationId, waiver.GetProperty("reservationId").GetString());
        Assert.Equal(JsonValueKind.Null, waiver.GetProperty("loanId").ValueKind);
        // LED-2: the time of the waive request, not the no-show fee's 2030-03-03T00:00:00Z.
        Assert.StartsWith("2030-03-04T10:00:", waiver.GetProperty("postedAt").GetString());
    }

    [Fact]
    public async Task An_entry_can_be_waived_only_once()
    {
        var waiver = await (await WaiveAsync(IdOf("late-fee"))).ReadJsonAsync();

        await (await WaiveAsync(IdOf("late-fee"))).ShouldBeProblemAsync(409, "invalid-state");
        await (await WaiveAsync(waiver.GetProperty("id").GetString()!)).ShouldBeProblemAsync(409, "invalid-state");
    }

    [Theory]
    [InlineData("rental-fee")]
    [InlineData("payment")]
    public async Task Other_types_cannot_be_waived(string type)
    {
        await (await WaiveAsync(IdOf(type))).ShouldBeProblemAsync(409, "invalid-state");
    }

    [Fact]
    public async Task Any_request_body_is_ignored()
    {
        var response = await app.As(_staff).SendJsonAsync(HttpMethod.Post, $"/ledger-entries/{IdOf("late-fee")}/waive", "not json {");

        Assert.Equal(201, (int)response.StatusCode);
    }

    [Fact]
    public async Task A_member_waiving_their_own_entry_is_forbidden()
    {
        await (await WaiveAsync(IdOf("late-fee"), _member)).ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task A_member_naming_another_members_entry_gets_404()
    {
        var other = await app.CreateMemberAsync();

        await (await WaiveAsync(IdOf("late-fee"), other)).ShouldBeProblemAsync(404, "not-found");
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("nope")]
    public async Task An_unknown_entry_is_404(string id)
    {
        await (await WaiveAsync(id)).ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task A_suspended_staff_member_cannot_waive()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(staff.Id, "suspended");

        await (await WaiveAsync(IdOf("rental-fee"), staff)).ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task Concurrent_waives_of_one_entry_have_one_winner()
    {
        var before = await app.BalanceOfAsync(_member.Id);
        var client = app.As(_staff);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => client.PostAsync($"/ledger-entries/{IdOf("late-fee")}/waive", null)));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            await response.ShouldBeProblemAsync(409, "invalid-state");
        }
        Assert.Equal(before - 1200, await app.BalanceOfAsync(_member.Id));
    }
}
