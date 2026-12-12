using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Ledger;

public class StatementTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private async Task PayAtAsync(string memberId, string at, long amount)
    {
        await MoveClockAsync(at);
        await ApiClient.ExpectAsync(await Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, new { amountCents = amount }), 201);
    }

    [Fact]
    public async Task LED6_statement_window_opening_running_and_closing_balances()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        await PayAtAsync(memberId, "2030-03-01T23:59:59Z", 1);  // the day before: opening balance
        await PayAtAsync(memberId, "2030-03-02T00:00:00Z", 10); // first day of the window
        await PayAtAsync(memberId, "2030-03-04T23:59:59Z", 100); // last day of the window
        await PayAtAsync(memberId, "2030-03-05T00:00:00Z", 1000); // after

        var statement = await Api.GetJsonAsync($"/members/{memberId}/statement?from=2030-03-02&to=2030-03-04", key);

        Assert.Equal(-1, statement.GetProperty("openingBalanceCents").GetInt64());
        var entries = statement.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal([-10L, -100L], entries.Select(e => e.GetProperty("amountCents").GetInt64()));
        Assert.Equal([-11L, -111L], entries.Select(e => e.GetProperty("balanceAfterCents").GetInt64()));
        Assert.Equal("2030-03-02T00:00:00Z", Str(entries[0], "postedAt"));
        Assert.Equal("payment", Str(entries[0], "type"));
        Assert.Equal(memberId, Str(entries[0], "memberId"));
        Assert.Equal(JsonValueKind.Null, entries[0].GetProperty("waivesEntryId").ValueKind);
        Assert.Equal(-111, statement.GetProperty("closingBalanceCents").GetInt64());
    }

    [Fact]
    public async Task LED6_no_entries_closing_equals_opening()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await PayAtAsync(memberId, "2030-03-01T12:00:00Z", 7);

        var statement = await Api.GetJsonAsync($"/members/{memberId}/statement?from=2030-03-05&to=2030-03-05");

        Assert.Equal(-7, statement.GetProperty("openingBalanceCents").GetInt64());
        Assert.Empty(statement.GetProperty("entries").EnumerateArray());
        Assert.Equal(-7, statement.GetProperty("closingBalanceCents").GetInt64());
    }

    [Fact]
    public async Task LED6_entries_sorted_by_postedAt_then_id_and_no_show_at_midnight()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        await Api.ReserveAsync(key, await ToolAsync(new { dailyFeeCents = 40 }), Day(1), Day(2));
        await Api.ReserveAsync(key, await ToolAsync(new { dailyFeeCents = 60 }), Day(1), Day(3));
        await MoveClockAsync("2030-03-03T08:00:00Z");

        var statement = await Api.GetJsonAsync($"/members/{memberId}/statement?from=2030-03-01&to=2030-03-31", key);

        var entries = statement.GetProperty("entries").EnumerateArray().ToList();
        Assert.All(entries, e => Assert.Equal("2030-03-03T00:00:00Z", Str(e, "postedAt")));
        Assert.Equal(entries.Select(e => Str(e, "id")).Order(StringComparer.Ordinal), entries.Select(e => Str(e, "id")));
        Assert.Equal(100, statement.GetProperty("closingBalanceCents").GetInt64());
    }

    [Theory]
    [InlineData("from=2030-03-05&to=2030-03-04", "to")]
    [InlineData("from=2030-01-01&to=2031-01-03", "to")]
    [InlineData("to=2030-03-04", "from")]
    [InlineData("from=2030-03-04", "to")]
    [InlineData("from=x&to=y", "from", "to")]
    public async Task LED6_validation(string query, params string[] keys)
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        await Problem.AssertValidationAsync(await Api.GetAsync($"/members/{memberId}/statement?{query}", ApiClient.AdminKey), keys);
    }

    [Fact]
    public async Task LED6_366_days_is_allowed()
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        Assert.Equal(200, (int)(await Api.GetAsync($"/members/{memberId}/statement?from=2030-01-01&to=2031-01-02", ApiClient.AdminKey)).StatusCode);
    }

    [Fact]
    public async Task LED6_owner_or_staff_others_get_404()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var (_, otherKey) = await Api.CreateMemberAsync();
        var (_, staffKey) = await Api.CreateMemberAsync("staff");
        const string query = "from=2030-03-01&to=2030-03-02";

        Assert.Equal(200, (int)(await Api.GetAsync($"/members/{memberId}/statement?{query}", key)).StatusCode);
        Assert.Equal(200, (int)(await Api.GetAsync($"/members/{memberId}/statement?{query}", staffKey)).StatusCode);
        await Problem.AssertAsync(await Api.GetAsync($"/members/{memberId}/statement?{query}", otherKey), 404, "not-found");
    }
}
