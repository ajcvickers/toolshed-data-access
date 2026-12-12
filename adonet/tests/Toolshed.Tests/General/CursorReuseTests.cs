using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.General;

/// <summary>
/// Cursors never expire (PAGE-1), so they cannot be purged; instead a page boundary that was already issued gets the
/// same cursor again, and repeated walks of a list add no rows.
/// </summary>
public class CursorReuseTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private async Task<string> NextCursorAsync(string path) =>
        (await Api.GetJsonAsync(path)).GetProperty("nextCursor").GetString()!;

    [Fact]
    public async Task PAGE1_the_same_page_boundary_gets_the_same_cursor()
    {
        for (var i = 0; i < 3; i++) await Api.CreateToolAsync();
        var cursorsBefore = (long)(await Fixture.ScalarAsync("SELECT count(*) FROM page_cursors"))!;

        var first = await NextCursorAsync("/tools?limit=1");
        var again = await NextCursorAsync("/tools?limit=1");
        var otherFilter = await NextCursorAsync("/tools?limit=1&sort=-name");
        var followed = await NextCursorAsync($"/tools?limit=1&cursor={first}");
        var followedAgain = await NextCursorAsync($"/tools?limit=1&cursor={again}");

        Assert.Equal(first, again);
        Assert.Equal(followed, followedAgain);
        Assert.NotEqual(first, otherFilter);
        Assert.NotEqual(first, followed);
        Assert.Equal(cursorsBefore + 3, (long)(await Fixture.ScalarAsync("SELECT count(*) FROM page_cursors"))!);
    }
}
