using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Paging;

/// <summary>
/// PAGE-1 (stage-1 v0.10, C-13): a page with a non-null <c>nextCursor</c> holds exactly <c>limit</c> items (20 without
/// <c>limit</c>); only the last page may hold fewer. Each list holds more items than one page. Today is 2030-03-01.
/// </summary>
public class FullPageTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        // 24 members in all, with a reservation and a loan for each of the first five, each on its own tool.
        for (var i = 0; i < 22; i++)
        {
            var member = await app.CreateMemberAsync();
            if (i < 5)
            {
                await app.ReserveAsync(member, (await app.CreateToolAsync()).Id, "2030-03-10", "2030-03-12");
                await app.WalkInAsync(_staff, (await app.CreateToolAsync()).Id, member.Id, "2030-03-05");
            }
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("/members", 2)]
    [InlineData("/members", 7)]
    [InlineData("/tools", 3)]
    [InlineData("/tools", 4)]
    [InlineData("/reservations", 2)]
    [InlineData("/reservations", 3)]
    [InlineData("/loans", 2)]
    [InlineData("/loans", 4)]
    public async Task Every_page_but_the_last_holds_exactly_limit_items(string path, int limit)
    {
        var (all, allCursor) = await PageAsync($"{path}?limit=100");
        Assert.Null(allCursor);
        Assert.True(all.Count > limit);

        var walked = new List<string>();
        string? cursor = null;
        do
        {
            var (items, next) = await PageAsync(cursor is null ? $"{path}?limit={limit}" : $"{path}?limit={limit}&cursor={cursor}");
            if (next is not null)
            {
                Assert.Equal(limit, items.Count);
            }
            else
            {
                Assert.InRange(items.Count, 1, limit);
            }
            walked.AddRange(items);
            cursor = next;
        } while (cursor is not null);

        Assert.Equal(all, walked);
    }

    [Fact]
    public async Task Without_limit_a_page_that_has_a_next_cursor_holds_20_items()
    {
        var (first, cursor) = await PageAsync("/members");
        Assert.NotNull(cursor);
        Assert.Equal(20, first.Count);

        var (rest, last) = await PageAsync($"/members?cursor={cursor}");
        Assert.Null(last);
        Assert.Equal(4, rest.Count);
    }

    private async Task<(List<string> Ids, string? Cursor)> PageAsync(string pathAndQuery)
    {
        var response = await app.As(_staff).GetAsync(pathAndQuery);
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        var cursor = body.GetProperty("nextCursor");
        return (body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).ToList(),
            cursor.ValueKind == JsonValueKind.Null ? null : cursor.GetString());
    }
}
