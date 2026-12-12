using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Reservations;

/// <summary>RES-10. Every test starts from a reset at 2030-03-01 with the same reservations.</summary>
public class ListReservationsTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _alice = null!, _bob = null!;
    private TestTool _drill = null!, _saw = null!;
    private readonly Dictionary<string, string> _ids = new();

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _alice = await app.CreateMemberAsync();
        _bob = await app.CreateMemberAsync();
        _drill = await app.CreateToolAsync();
        _saw = await app.CreateToolAsync();
        _ids["alice-drill"] = await app.ReserveAsync(_alice, _drill.Id, "2030-03-05", "2030-03-06");
        _ids["alice-saw"] = await app.ReserveAsync(_alice, _saw.Id, "2030-03-03", "2030-03-04");
        _ids["bob-drill"] = await app.ReserveAsync(_bob, _drill.Id, "2030-03-02", "2030-03-03");
        _ids["bob-saw"] = await app.ReserveAsync(_bob, _saw.Id, "2030-03-05", "2030-03-07");
        Assert.Equal(200, (int)(await app.Admin().PostAsync($"/reservations/{_ids["bob-saw"]}/cancel", null)).StatusCode);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(List<string> Keys, string? NextCursor)> ListAsync(string query, HttpClient? client = null)
    {
        var response = await (client ?? app.Admin()).GetAsync("/reservations" + query);
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        var byId = _ids.ToDictionary(p => p.Value, p => p.Key);
        var next = body.GetProperty("nextCursor");
        return (body.GetProperty("items").EnumerateArray().Select(i => byId[i.GetProperty("id").GetString()!]).ToList(),
            next.ValueKind == JsonValueKind.Null ? null : next.GetString());
    }

    /// <summary>The expected order: startDate, then id.</summary>
    private List<string> Ordered(params string[] keys) =>
        keys.Select(k => (Key: k, Start: k switch
            {
                "bob-drill" => "2030-03-02",
                "alice-saw" => "2030-03-03",
                _ => "2030-03-05",
            }))
            .OrderBy(x => x.Start, StringComparer.Ordinal).ThenBy(x => _ids[x.Key], StringComparer.Ordinal)
            .Select(x => x.Key).ToList();

    [Fact]
    public async Task Staff_see_every_reservation_by_start_date_then_id()
    {
        var (keys, next) = await ListAsync("");

        Assert.Equal(Ordered("alice-drill", "alice-saw", "bob-drill", "bob-saw"), keys);
        Assert.Null(next);
    }

    [Fact]
    public async Task Items_are_full_reservation_resources()
    {
        var body = await (await app.Admin().GetAsync("/reservations?status=cancelled")).ReadJsonAsync();

        var item = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal(_bob.Id, item.GetProperty("memberId").GetString());
        Assert.Equal(_saw.Id, item.GetProperty("toolId").GetString());
        Assert.Equal("2030-03-07", item.GetProperty("endDate").GetString());
        Assert.Equal("cancelled", item.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("loanId").ValueKind);
        Assert.True(item.TryGetProperty("dailyFeeCents", out _));
        Assert.True(item.TryGetProperty("createdAt", out _));
    }

    [Fact]
    public async Task A_member_sees_only_their_own()
    {
        Assert.Equal(Ordered("alice-drill", "alice-saw"), (await ListAsync("", app.As(_alice))).Keys);
        Assert.Empty((await ListAsync($"?memberId={_bob.Id}", app.As(_alice))).Keys);
        Assert.Equal(Ordered("alice-drill"), (await ListAsync($"?toolId={_drill.Id}", app.As(_alice))).Keys);
    }

    [Fact]
    public async Task Filters_combine()
    {
        Assert.Equal(Ordered("alice-drill", "alice-saw"), (await ListAsync($"?memberId={_alice.Id}")).Keys);
        Assert.Equal(Ordered("alice-drill", "bob-drill"), (await ListAsync($"?toolId={_drill.Id}")).Keys);
        Assert.Equal(["bob-saw"], (await ListAsync("?status=cancelled")).Keys);
        Assert.Equal(Ordered("alice-drill", "alice-saw", "bob-drill", "bob-saw"), (await ListAsync("?status=cancelled&status=reserved")).Keys);
        Assert.Equal(["bob-drill"], (await ListAsync($"?memberId={_bob.Id}&toolId={_drill.Id}&status=reserved")).Keys);
    }

    [Theory]
    [InlineData("?memberId=nope")]
    [InlineData("?memberId=")]
    [InlineData("?toolId=")]
    [InlineData("?toolId=%C3%A9")]
    [InlineData("?status=expired")]
    public async Task Unknown_or_empty_ids_give_an_empty_list(string query)
    {
        Assert.Empty((await ListAsync(query)).Keys);
    }

    [Theory]
    [InlineData("?memberId=a&memberId=b", "memberId")]
    [InlineData("?toolId=a&toolId=a", "toolId")]
    [InlineData("?status=bogus", "status")]
    [InlineData("?status=", "status")]
    [InlineData("?status=Reserved&limit=0", "limit,status")]
    public async Task Invalid_parameters_are_keyed(string query, string keys)
    {
        await CreateMemberTests.AssertValidationKeysAsync(await app.Admin().GetAsync("/reservations" + query), keys.Split(','));
    }

    [Fact]
    public async Task Walking_one_at_a_time_returns_each_once_in_order()
    {
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var (keys, next) = await ListAsync("?limit=1" + (cursor is null ? "" : "&cursor=" + cursor));
            seen.AddRange(keys);
            cursor = next;
        } while (cursor is not null);

        Assert.Equal(Ordered("alice-drill", "alice-saw", "bob-drill", "bob-saw"), seen);
    }

    [Fact]
    public async Task A_cursor_is_tied_to_the_callers_scope()
    {
        var (_, staffCursor) = await ListAsync("?limit=1");
        Assert.NotNull(staffCursor);

        var response = await app.As(_alice).GetAsync("/reservations?limit=1&cursor=" + staffCursor);

        await response.ShouldBeProblemAsync(400, "invalid-cursor");
    }

    [Fact]
    public async Task A_cursor_is_tied_to_its_member_filter()
    {
        var (_, cursor) = await ListAsync($"?limit=1&memberId={_alice.Id}");
        Assert.NotNull(cursor);

        Assert.Single((await ListAsync($"?limit=1&memberId={_alice.Id}&cursor=" + cursor)).Keys);
        await (await app.Admin().GetAsync($"/reservations?limit=1&memberId={_bob.Id}&cursor=" + cursor)).ShouldBeProblemAsync(400, "invalid-cursor");
        await (await app.Admin().GetAsync("/reservations?limit=1&cursor=" + cursor)).ShouldBeProblemAsync(400, "invalid-cursor");
    }

    [Fact]
    public async Task A_cursor_is_tied_to_its_filters()
    {
        var (_, cursor) = await ListAsync("?limit=1&status=reserved&status=cancelled");

        Assert.Single((await ListAsync("?limit=1&status=cancelled&status=reserved&cursor=" + cursor)).Keys);
        await (await app.Admin().GetAsync("/reservations?limit=1&cursor=" + cursor)).ShouldBeProblemAsync(400, "invalid-cursor");
        await (await app.Admin().GetAsync($"/reservations?limit=1&status=reserved&status=cancelled&toolId={_saw.Id}&cursor=" + cursor))
            .ShouldBeProblemAsync(400, "invalid-cursor");
    }

    [Fact]
    public async Task Unknown_reservation_routes_still_404()
    {
        await (await app.Admin().GetAsync("/reservations/x/y")).ShouldBeProblemAsync(404, "not-found");
    }
}
