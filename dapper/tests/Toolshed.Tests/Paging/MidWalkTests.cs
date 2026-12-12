using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Tools;

namespace Toolshed.Tests.Paging;

/// <summary>
/// PAGE-2: items inserted or removed between page requests (and PAGE-1's default page size, over HTTP). An item that exists, matches and keeps its sort keys throughout
/// the walk appears exactly once. Each test reads the first page of two, changes the data, then follows the cursors.
/// Today is 2030-03-01.
/// </summary>
public class MidWalkTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Reads the first page of <paramref name="path"/>, runs <paramref name="change"/>, then walks the rest.</summary>
    private async Task<(List<string> FirstPage, List<string> Others)> WalkAsync(string path, Func<List<string>, Task> change)
    {
        var separator = path.Contains('?') ? "&" : "?";
        var (first, cursor) = await PageAsync($"{path}{separator}limit=2");
        Assert.NotNull(cursor);
        await change(first);
        var rest = new List<string>();
        while (cursor is not null)
        {
            (var items, cursor) = await PageAsync($"{path}{separator}limit=2&cursor={cursor}");
            rest.AddRange(items);
        }
        return (first, rest);
    }

    private async Task<(List<string> Ids, string? Cursor)> PageAsync(string pathAndQuery)
    {
        var response = await app.As(_staff).GetAsync(pathAndQuery);
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        var cursor = body.GetProperty("nextCursor");
        return (body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).ToList(),
            cursor.ValueKind == System.Text.Json.JsonValueKind.Null ? null : cursor.GetString());
    }

    [Fact]
    public async Task Members_survive_an_earlier_member_leaving_the_filter()
    {
        var ids = new List<string>();
        for (var i = 0; i < 5; i++) ids.Add((await app.CreateMemberAsync()).Id);

        var (first, rest) = await WalkAsync("/members?role=member&status=active", page => app.SetStatusAsync(page[^1], "suspended"));

        Assert.Equal(ids[..2], first);
        Assert.Equal(ids[2..], rest);
    }

    [Fact]
    public async Task Members_survive_a_member_inserted_before_the_cursor()
    {
        var ids = new List<string>();
        for (var i = 0; i < 4; i++) ids.Add((await app.CreateMemberAsync()).Id);

        var (first, rest) = await WalkAsync("/members?role=member", async _ =>
        {
            // Created with an earlier clock, so it sorts before every other member.
            await app.SetClockAsync(new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            await app.CreateMemberAsync();
            await app.SetClockAsync(TestReservations.Now);
        });

        Assert.Equal(ids[..2], first);
        Assert.Equal(ids[2..], rest);
    }

    [Fact]
    public async Task Reservations_survive_an_earlier_reservation_being_cancelled()
    {
        var tool = await app.CreateToolAsync();
        var members = new List<TestMember>();
        var ids = new List<string>();
        for (var day = 2; day <= 6; day++)
        {
            var member = await app.CreateMemberAsync();
            members.Add(member);
            ids.Add(await app.ReserveAsync(member, tool.Id, $"2030-03-{day:D2}", $"2030-03-{day + 1:D2}"));
        }

        var (first, rest) = await WalkAsync("/reservations?status=reserved", async _ =>
            Assert.Equal(200, (int)(await app.As(members[1]).PostAsync($"/reservations/{ids[1]}/cancel", null)).StatusCode));

        Assert.Equal(ids[..2], first);
        Assert.Equal(ids[2..], rest);
    }

    [Fact]
    public async Task Loans_survive_an_earlier_loan_being_returned()
    {
        var alice = await app.CreateMemberAsync();
        var bob = await app.CreateMemberAsync();
        var ids = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await app.WalkInAsync(_staff, (await app.CreateToolAsync()).Id, (i < 3 ? alice : bob).Id, "2030-03-05"));
        }
        ids.Sort(string.CompareOrdinal); // same checkout date, so ordered by id

        var (first, rest) = await WalkAsync("/loans?status=active", async page =>
            Assert.Equal(200, (int)(await app.As(_staff).PostAsJsonAsync($"/loans/{page[^1]}/return", new { condition = "good" })).StatusCode));

        Assert.Equal(ids[..2], first);
        Assert.Equal(ids[2..], rest);
    }

    [Fact]
    public async Task Tools_survive_an_earlier_tool_being_retired_and_another_inserted()
    {
        var tools = new List<TestTool>();
        foreach (var name in new[] { "b1", "b2", "b3", "b4", "b5" }) tools.Add(await app.CreateToolAsync(name: name));
        var ids = tools.Select(t => t.Id).ToList();

        var (first, rest) = await WalkAsync("/tools", async _ =>
        {
            await PatchToolTests.RetireAsync(app, tools[1]);
            await app.CreateToolAsync(name: "a0");
            await app.CreateToolAsync(name: "a1");
        });

        Assert.Equal(ids[..2], first);
        Assert.Equal(ids[2..], rest);
    }

    [Fact]
    public async Task The_default_page_size_is_20()
    {
        for (var i = 0; i < 21; i++) await app.CreateToolAsync(name: $"t{i:D2}");

        var (items, cursor) = await PageAsync("/tools");

        Assert.Equal(20, items.Count);
        Assert.NotNull(cursor);
        Assert.Single((await PageAsync("/tools?cursor=" + cursor)).Ids);
    }
}
