using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Ledger;

/// <summary>
/// LED-6. Payments of 100, 200, 300 and 400 posted at 2030-03-01T09:00, 03-05T00:00:00, 03-07T23:59:59 and 03-08T00:00:00.
/// </summary>
public class StatementTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
        await PayAsync(100);
        await app.SetClockAsync(new DateTime(2030, 3, 5, 0, 0, 0, DateTimeKind.Utc));
        await PayAsync(200);
        await app.SetClockAsync(new DateTime(2030, 3, 7, 23, 59, 59, DateTimeKind.Utc));
        await PayAsync(300);
        await app.SetClockAsync(new DateTime(2030, 3, 8, 0, 0, 0, DateTimeKind.Utc));
        await PayAsync(400);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task PayAsync(long amountCents)
    {
        var response = await app.As(_staff).PostAsJsonAsync($"/members/{_member.Id}/payments", new { amountCents });
        Assert.Equal(201, (int)response.StatusCode);
    }

    private Task<HttpResponseMessage> StatementAsync(string query, TestMember? caller = null, string? memberId = null) =>
        app.As(caller ?? _staff).GetAsync($"/members/{memberId ?? _member.Id}/statement{query}");

    [Fact]
    public async Task A_statement_covers_whole_days_with_running_balances()
    {
        var response = await StatementAsync("?from=2030-03-05&to=2030-03-07");

        Assert.Equal(200, (int)response.StatusCode);
        var statement = await response.ReadJsonAsync();
        Assert.Equal(-100, statement.GetProperty("openingBalanceCents").GetInt64());
        var entries = statement.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal([-200L, -300L], entries.Select(e => e.GetProperty("amountCents").GetInt64()));
        Assert.Equal([-300L, -600L], entries.Select(e => e.GetProperty("balanceAfterCents").GetInt64()));
        Assert.Equal(["2030-03-05T00:00:00Z", "2030-03-07T23:59:59Z"], entries.Select(e => e.GetProperty("postedAt").GetString()));
        Assert.Equal(-600, statement.GetProperty("closingBalanceCents").GetInt64());
        var first = entries[0];
        Assert.Equal(_member.Id, first.GetProperty("memberId").GetString());
        Assert.Equal("payment", first.GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("loanId").ValueKind);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("reservationId").ValueKind);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("waivesEntryId").ValueKind);
        Assert.Equal(32, first.GetProperty("id").GetString()!.Length);
    }

    [Fact]
    public async Task An_empty_range_closes_at_the_opening_balance()
    {
        var statement = await (await StatementAsync("?from=2030-03-02&to=2030-03-04")).ReadJsonAsync();

        Assert.Equal(-100, statement.GetProperty("openingBalanceCents").GetInt64());
        Assert.Empty(statement.GetProperty("entries").EnumerateArray());
        Assert.Equal(-100, statement.GetProperty("closingBalanceCents").GetInt64());
    }

    [Fact]
    public async Task One_day_and_366_days_are_allowed()
    {
        var oneDay = await (await StatementAsync("?from=2030-03-08&to=2030-03-08")).ReadJsonAsync();
        var long366 = await (await StatementAsync("?from=2029-03-08&to=2030-03-09")).ReadJsonAsync();

        Assert.Equal(-600, oneDay.GetProperty("openingBalanceCents").GetInt64());
        Assert.Equal(-1000, oneDay.GetProperty("closingBalanceCents").GetInt64());
        Assert.Equal(0, long366.GetProperty("openingBalanceCents").GetInt64());
        Assert.Equal(4, long366.GetProperty("entries").GetArrayLength());
        Assert.Equal(-1000, long366.GetProperty("closingBalanceCents").GetInt64());
    }

    [Fact]
    public async Task Entries_posted_in_the_same_second_are_ordered_by_id()
    {
        var member = await app.CreateMemberAsync();
        var client = app.As(_staff);
        await Task.WhenAll(Enumerable.Range(1, 6).Select(i =>
            client.PostAsJsonAsync($"/members/{member.Id}/payments", new { amountCents = i })));

        var statement = await (await StatementAsync("?from=2030-03-08&to=2030-03-08", memberId: member.Id)).ReadJsonAsync();

        var entries = statement.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(6, entries.Count);
        var keys = entries.Select(e => (e.GetProperty("postedAt").GetString()!, e.GetProperty("id").GetString()!)).ToList();
        Assert.Equal(keys.OrderBy(k => k.Item1, StringComparer.Ordinal).ThenBy(k => k.Item2, StringComparer.Ordinal), keys);
        var running = 0L;
        foreach (var entry in entries)
        {
            running += entry.GetProperty("amountCents").GetInt64();
            Assert.Equal(running, entry.GetProperty("balanceAfterCents").GetInt64());
        }
    }

    [Theory]
    [InlineData("", "from,to")]
    [InlineData("?from=2030-03-05", "to")]
    [InlineData("?to=2030-03-05", "from")]
    [InlineData("?from=2030-03-06&to=2030-03-05", "to")]
    [InlineData("?from=2029-03-08&to=2030-03-10", "to")]
    [InlineData("?from=bad&to=2030-03-05", "from")]
    [InlineData("?from=2030-02-30&to=2030-03-05", "from")]
    [InlineData("?from=2030-03-05&to=2030-03-05&to=2030-03-06", "to")]
    [InlineData("?from=&to=", "from,to")]
    public async Task Invalid_ranges_are_keyed(string query, string keys)
    {
        await CreateMemberTests.AssertValidationKeysAsync(await StatementAsync(query), keys.Split(','));
    }

    [Fact]
    public async Task The_owner_sees_their_statement()
    {
        var response = await StatementAsync("?from=2030-03-01&to=2030-03-08", _member);

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task Another_member_gets_404_even_with_a_bad_range()
    {
        var other = await app.CreateMemberAsync();

        var response = await StatementAsync("", other);

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task An_unknown_member_is_404()
    {
        var response = await StatementAsync("?from=2030-03-01&to=2030-03-08", memberId: "nope");

        await response.ShouldBeProblemAsync(404, "not-found");
    }
}
