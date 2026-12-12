using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

/// <summary>MEM-6 and PAGE-1..3. Every test starts from a reset with a known set of members.</summary>
public class ListMembersTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _alice = null!, _bob = null!, _carol = null!, _dave = null!, _eve = null!;
    private string _adminId = null!;

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        _adminId = (await (await app.Admin().GetAsync("/members/me")).ReadJsonAsync()).GetProperty("id").GetString()!;
        _alice = await app.CreateMemberAsync("member", "alice@example.org", "Alice");
        _bob = await app.CreateMemberAsync("staff", "bob@EXAMPLE.org", "Bob 100%");
        _carol = await app.CreateMemberAsync("member", "carol@test.net", "Carol_C");
        _dave = await app.CreateMemberAsync("admin", "dave@test.net", "Dave");
        _eve = await app.CreateMemberAsync("member", "eve@test.net", "Eve");
        await app.SetStatusAsync(_carol.Id, "suspended");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(List<JsonElement> Items, string? NextCursor)> ListAsync(string query, HttpClient? client = null)
    {
        var response = await (client ?? app.Admin()).GetAsync("/members" + query);
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        var next = body.GetProperty("nextCursor");
        return (body.GetProperty("items").EnumerateArray().ToList(),
            next.ValueKind == JsonValueKind.Null ? null : next.GetString());
    }

    private static List<string> Ids(IEnumerable<JsonElement> items) => items.Select(i => i.GetProperty("id").GetString()!).ToList();

    private async Task<string> CursorAsync(string query)
    {
        var (_, next) = await ListAsync(query);
        Assert.NotNull(next);
        return next;
    }

    [Fact]
    public async Task Members_are_forbidden_before_validation()
    {
        var response = await app.As(_alice).GetAsync("/members?limit=0");

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Staff_list_every_member_in_created_order()
    {
        var (items, next) = await ListAsync("", app.As(_bob));

        Assert.Null(next);
        Assert.Equal(new[] { _adminId, _alice.Id, _bob.Id, _carol.Id, _dave.Id, _eve.Id }.Order(), Ids(items).Order());
        var keys = items.Select(i => (i.GetProperty("createdAt").GetString()!, i.GetProperty("id").GetString()!)).ToList();
        Assert.Equal(keys.OrderBy(k => k.Item1, StringComparer.Ordinal).ThenBy(k => k.Item2, StringComparer.Ordinal), keys);
        var alice = items.Single(i => i.GetProperty("id").GetString() == _alice.Id);
        Assert.Equal("alice@example.org", alice.GetProperty("email").GetString());
        Assert.Equal("Alice", alice.GetProperty("displayName").GetString());
        Assert.Equal("member", alice.GetProperty("role").GetString());
        Assert.Equal("active", alice.GetProperty("status").GetString());
        Assert.Equal(0, alice.GetProperty("balanceCents").GetInt64());
        Assert.True(alice.TryGetProperty("createdAt", out _));
        Assert.All(items, i => Assert.False(i.TryGetProperty("apiKey", out _)));
    }

    [Fact]
    public async Task Following_cursors_returns_each_member_once_in_order()
    {
        var (all, _) = await ListAsync("");
        var seen = new List<string>();
        var pageSizes = new List<int>();
        string? cursor = null;
        do
        {
            var (items, next) = await ListAsync("?limit=2" + (cursor is null ? "" : "&cursor=" + cursor));
            seen.AddRange(Ids(items));
            pageSizes.Add(items.Count);
            cursor = next;
        } while (cursor is not null);

        Assert.Equal(Ids(all), seen);
        Assert.Equal([2, 2, 2], pageSizes);
    }

    [Fact]
    public async Task A_cursor_can_be_reused()
    {
        var cursor = await CursorAsync("?limit=2");

        var first = await ListAsync("?limit=2&cursor=" + cursor);
        var second = await ListAsync("?limit=2&cursor=" + cursor);

        Assert.Equal(Ids(first.Items), Ids(second.Items));
        Assert.Equal(first.NextCursor, second.NextCursor);
    }

    [Fact]
    public async Task A_member_created_mid_walk_appears_once()
    {
        var (firstPage, cursor) = await ListAsync("?limit=2");
        var latecomer = await app.CreateMemberAsync();
        var seen = Ids(firstPage);
        while (cursor is not null)
        {
            var (items, next) = await ListAsync("?limit=2&cursor=" + cursor);
            seen.AddRange(Ids(items));
            cursor = next;
        }

        Assert.Single(seen, id => id == latecomer.Id);
        Assert.Equal(7, seen.Distinct().Count());
        Assert.Equal(7, seen.Count);
    }

    [Fact]
    public async Task Role_and_status_filters_match_any_of_their_values()
    {
        Assert.Equal(new[] { _adminId, _bob.Id, _dave.Id }.Order(), Ids((await ListAsync("?role=staff&role=admin")).Items).Order());
        Assert.Equal([_carol.Id], Ids((await ListAsync("?status=suspended")).Items));
        Assert.Equal(new[] { _alice.Id, _eve.Id }.Order(), Ids((await ListAsync("?role=member&status=active")).Items).Order());
    }

    [Theory]
    [InlineData("?q=EXAMPLE.ORG", "alice,bob")]
    [InlineData("?q=b", "bob")]
    [InlineData("?q=%25", "bob")]
    [InlineData("?q=_", "carol")]
    [InlineData("?q=%20100", "bob")]
    [InlineData("?q=carol_c", "carol")]
    [InlineData("?q=%2A", "")]
    [InlineData("?q=TEST.NET&role=member", "carol,eve")]
    public async Task Q_matches_a_literal_case_insensitive_substring_of_email_or_display_name(string query, string expected)
    {
        var byName = new Dictionary<string, string>
        {
            ["alice"] = _alice.Id, ["bob"] = _bob.Id, ["carol"] = _carol.Id, ["dave"] = _dave.Id, ["eve"] = _eve.Id,
        };

        var (items, _) = await ListAsync(query);

        var expectedIds = expected.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(n => byName[n]).Order();
        Assert.Equal(expectedIds, Ids(items).Order());
    }

    [Fact]
    public async Task An_empty_q_matches_everything()
    {
        Assert.Equal(6, (await ListAsync("?q=")).Items.Count);
    }

    [Theory]
    [InlineData("?q=a&q=b", "q")]
    [InlineData("?q=&q=", "q")]
    [InlineData("?role=bogus&limit=0&status=", "limit,role,status")]
    [InlineData("?limit=101", "limit")]
    [InlineData("?limit=1&limit=1", "limit")]
    [InlineData("?cursor=a&cursor=b", "cursor")]
    [InlineData("?limit=0&cursor=garbage", "limit")]
    public async Task Invalid_parameters_are_keyed_exactly(string query, string keys)
    {
        var response = await app.Admin().GetAsync("/members" + query);

        await CreateMemberTests.AssertValidationKeysAsync(response, keys.Split(','));
    }

    [Theory]
    [InlineData("?role=member&role=member&limit=1")]
    [InlineData("?limit=5&role=member")]
    [InlineData("?role=member&q=")]
    [InlineData("?role=member&unknown=1")]
    public async Task A_cursor_works_with_equivalent_filters(string query)
    {
        var cursor = await CursorAsync("?role=member&limit=1");

        var (items, _) = await ListAsync(query + "&cursor=" + cursor);

        Assert.DoesNotContain(_alice.Id, Ids(items));
    }

    [Theory]
    [InlineData("?role=staff")]
    [InlineData("")]
    [InlineData("?role=member&role=staff")]
    [InlineData("?role=member&status=active")]
    [InlineData("?role=member&q=x")]
    public async Task A_cursor_with_different_filters_is_invalid(string query)
    {
        var cursor = await CursorAsync("?role=member&limit=1");

        var response = await app.Admin().GetAsync("/members" + query + (query.Length == 0 ? "?" : "&") + "cursor=" + cursor);

        await response.ShouldBeProblemAsync(400, "invalid-cursor");
    }

    [Theory]
    [InlineData("A")]
    [InlineData("")]
    public async Task A_tampered_or_foreign_cursor_is_invalid(string insert)
    {
        var cursor = await CursorAsync("?limit=1");
        var tampered = insert.Length > 0 ? cursor[..5] + insert + cursor[5..] : cursor[..5] + cursor[6..];

        foreach (var bad in new[] { tampered, "not-a-cursor-at-all.~", "short" })
        {
            var response = await app.Admin().GetAsync("/members?limit=1&cursor=" + Uri.EscapeDataString(bad));
            await response.ShouldBeProblemAsync(400, "invalid-cursor");
        }
    }
}
