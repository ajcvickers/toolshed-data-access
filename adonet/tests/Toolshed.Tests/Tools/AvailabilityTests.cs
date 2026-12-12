using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Reservations;

namespace Toolshed.Tests.Tools;

public class AvailabilityTests(ApiFixture fixture) : ReservationTestBase(fixture)
{
    private async Task<(string From, string To, string Kind)[]> BusyAsync(string toolId, string from, string to, string key = ApiClient.AdminKey) =>
        (await Api.GetJsonAsync($"/tools/{toolId}/availability?from={from}&to={to}", key))
            .GetProperty("busy").EnumerateArray()
            .Select(b => (b.GetProperty("from").GetString()!, b.GetProperty("to").GetString()!, b.GetProperty("kind").GetString()!))
            .ToArray();

    [Fact]
    public async Task TOOL8_busy_intervals_are_clipped_sorted_and_not_merged()
    {
        var toolId = await ToolAsync();
        await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(5), Day(8));
        await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(2), Day(5));
        await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(20), Day(22));
        var (_, key) = await Api.CreateMemberAsync();

        var busy = await BusyAsync(toolId, Day(3), Day(7), key);

        Assert.Equal([(Day(3), Day(5), "reservation"), (Day(5), Day(7), "reservation")], busy);
    }

    [Fact]
    public async Task TOOL8_ignores_condition_and_retirement_and_cancelled_reservations()
    {
        var toolId = await ToolAsync();
        await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(1), Day(2));
        var cancelled = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(3), Day(4)));
        await Api.PostAsync($"/reservations/{cancelled}/cancel", ApiClient.AdminKey);
        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { condition = "broken" },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        Assert.Equal([(Day(1), Day(2), "reservation")], await BusyAsync(toolId, Day(0), Day(10)));
    }

    [Theory]
    [InlineData("from={0}&to={0}", "to")]
    [InlineData("from={0}&to={1}", "to")]
    [InlineData("to={0}", "from")]
    [InlineData("from={0}", "to")]
    [InlineData("from=bad&to={0}", "from")]
    [InlineData("", "from", "to")]
    public async Task TOOL8_validation(string template, params string[] keys)
    {
        var toolId = await ToolAsync();

        var response = await Api.GetAsync($"/tools/{toolId}/availability?{string.Format(template, Day(0), Day(91))}", ApiClient.AdminKey);

        await Problem.AssertValidationAsync(response, keys);
    }

    [Fact]
    public async Task TOOL8_ninety_days_is_allowed_and_unknown_tool_is_404_first()
    {
        var toolId = await ToolAsync();

        Assert.Equal(200, (int)(await Api.GetAsync($"/tools/{toolId}/availability?from={Day(0)}&to={Day(90)}", ApiClient.AdminKey)).StatusCode);
        await Problem.AssertAsync(await Api.GetAsync("/tools/nope/availability", ApiClient.AdminKey), 404, "not-found");
    }

    [Fact]
    public async Task TOOL7_available_filter_excludes_overlapping_broken_and_retired()
    {
        var free = await ToolAsync(new { name = "Free" });
        var booked = await ToolAsync(new { name = "Booked" });
        await ToolAsync(new { name = "Broken", condition = "broken" });
        var adjacent = await ToolAsync(new { name = "Adjacent" });
        await Api.ReserveAsync(ApiClient.AdminKey, booked, Day(3), Day(5));
        await Api.ReserveAsync(ApiClient.AdminKey, adjacent, Day(5), Day(7));

        var page = await Api.GetJsonAsync($"/tools?availableFrom={Day(4)}&availableTo={Day(5)}");
        var names = page.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("name").GetString());

        Assert.Equal(["Adjacent", "Free"], names);
        Assert.NotNull(free);
    }

    [Fact]
    public async Task TOOL7_available_range_may_be_long_or_in_the_past()
    {
        // v0.9 C-5: only "both dates, given together, from < to"; TOOL-8's 90-day limit is for /tools/{id}/availability.
        await ToolAsync(new { name = "Free" });
        var booked = await ToolAsync(new { name = "Booked" });
        await Api.ReserveAsync(ApiClient.AdminKey, booked, Day(50), Day(52));

        IEnumerable<string?> Names(System.Text.Json.JsonElement page) =>
            page.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("name").GetString());

        Assert.Equal(["Free"], Names(await Api.GetJsonAsync($"/tools?availableFrom={Day(0)}&availableTo={Day(730)}")));
        Assert.Equal(["Booked", "Free"], Names(await Api.GetJsonAsync($"/tools?availableFrom={Day(-400)}&availableTo={Day(-399)}")));
    }

    [Theory]
    [InlineData("availableFrom={0}", "availableTo")]
    [InlineData("availableTo={0}", "availableFrom")]
    [InlineData("availableFrom={0}&availableTo={0}", "availableTo")]
    [InlineData("availableFrom={1}&availableTo={0}", "availableTo")]
    [InlineData("availableFrom=bad", "availableFrom", "availableTo")]
    [InlineData("availableFrom=bad&availableTo={0}", "availableFrom")]
    public async Task TOOL7_available_pair_validation(string template, params string[] keys) =>
        await Problem.AssertValidationAsync(
            await Api.GetAsync($"/tools?{string.Format(template, Day(1), Day(2))}", ApiClient.AdminKey), keys);

    [Fact]
    public async Task PAGE3_cursor_is_tied_to_the_available_range()
    {
        await ToolAsync();
        await ToolAsync();
        var page = await Api.GetJsonAsync($"/tools?availableFrom={Day(1)}&availableTo={Day(2)}&limit=1");
        var cursor = page.GetProperty("nextCursor").GetString();

        Assert.Equal(200, (int)(await Api.GetAsync($"/tools?availableFrom={Day(1)}&availableTo={Day(2)}&limit=1&cursor={cursor}", ApiClient.AdminKey)).StatusCode);
        await Problem.AssertAsync(await Api.GetAsync($"/tools?availableFrom={Day(1)}&availableTo={Day(3)}&limit=1&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
        Assert.Equal(JsonValueKind.String, page.GetProperty("nextCursor").ValueKind);
    }
}
