using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

/// <summary>TOOL-5, TOOL-7 and TOOL-8 with real blocking intervals (RES-6). Today is 2030-03-01.</summary>
public class ToolBlockingTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestTool _tool = null!;
    private TestMember _member = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _tool = await app.CreateToolAsync();
        _member = await app.CreateMemberAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Availability_lists_reservations_clipped_and_sorted()
    {
        var other = await app.CreateMemberAsync();
        await app.ReserveAsync(_member, _tool.Id, "2030-03-10", "2030-03-12");
        await app.ReserveAsync(other, _tool.Id, "2030-03-05", "2030-03-08");

        var response = await app.As(_member).GetAsync($"/tools/{_tool.Id}/availability?from=2030-03-06&to=2030-03-11");

        Assert.Equal(200, (int)response.StatusCode);
        var busy = (await response.ReadJsonAsync()).GetProperty("busy").EnumerateArray()
            .Select(b => (b.GetProperty("from").GetString(), b.GetProperty("to").GetString(), b.GetProperty("kind").GetString()));
        Assert.Equal([("2030-03-06", "2030-03-08", "reservation"), ("2030-03-10", "2030-03-11", "reservation")], busy);
    }

    [Fact]
    public async Task Availability_ignores_intervals_that_only_touch_the_range()
    {
        await app.ReserveAsync(_member, _tool.Id, "2030-03-05", "2030-03-08");

        var before = await (await app.Admin().GetAsync($"/tools/{_tool.Id}/availability?from=2030-03-01&to=2030-03-05")).ReadJsonAsync();
        var after = await (await app.Admin().GetAsync($"/tools/{_tool.Id}/availability?from=2030-03-08&to=2030-03-09")).ReadJsonAsync();

        Assert.Empty(before.GetProperty("busy").EnumerateArray());
        Assert.Empty(after.GetProperty("busy").EnumerateArray());
    }

    [Fact]
    public async Task A_reserved_tool_is_in_use_and_cannot_be_retired()
    {
        await app.ReserveAsync(_member, _tool.Id, "2030-03-05", "2030-03-08");
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/tools/{_tool.Id}");
        request.Headers.TryAddWithoutValidation("If-Match", _tool.ETag);

        await (await app.Admin().SendAsync(request)).ShouldBeProblemAsync(409, "tool-in-use");
    }

    [Fact]
    public async Task A_tool_whose_reservation_expired_can_be_retired()
    {
        await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");
        await app.SetClockAsync(new DateTime(2030, 3, 3, 0, 0, 0, DateTimeKind.Utc));

        await PatchToolTests.RetireAsync(app, _tool);
    }

    [Theory]
    [InlineData("2030-03-07", "2030-03-09", false)]
    [InlineData("2030-03-01", "2030-03-06", false)]
    [InlineData("2030-03-08", "2030-03-09", true)]
    [InlineData("2030-03-01", "2030-03-05", true)]
    public async Task The_availability_filter_excludes_tools_with_an_overlapping_interval(string from, string to, bool listed)
    {
        await app.ReserveAsync(_member, _tool.Id, "2030-03-05", "2030-03-08");

        var body = await (await app.Admin().GetAsync($"/tools?availableFrom={from}&availableTo={to}")).ReadJsonAsync();

        var ids = body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString());
        Assert.Equal(listed, ids.Contains(_tool.Id));
    }

    [Theory]
    [InlineData("2030-03-03", "2030-03-05", 409)]
    [InlineData("2030-03-04", "2030-03-06", 201)]
    public async Task A_loan_blocks_its_tool_until_the_due_date(string start, string end, int status)
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.WalkInAsync(staff, _tool.Id, _member.Id, "2030-03-04");
        var other = await app.CreateMemberAsync();

        var response = await app.As(other).PostAsJsonAsync("/reservations", new { toolId = _tool.Id, startDate = start, endDate = end });

        Assert.Equal(status, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("2030-03-05", "2030-03-06", 409)]
    [InlineData("2030-03-06", "2030-03-07", 201)]
    public async Task An_overdue_loan_blocks_its_tool_through_today(string start, string end, int status)
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.WalkInAsync(staff, _tool.Id, _member.Id, "2030-03-03");
        await app.SetClockAsync(new DateTime(2030, 3, 5, 9, 0, 0, DateTimeKind.Utc));
        var other = await app.CreateMemberAsync();

        var response = await app.As(other).PostAsJsonAsync("/reservations", new { toolId = _tool.Id, startDate = start, endDate = end });

        Assert.Equal(status, (int)response.StatusCode);
    }

    [Fact]
    public async Task Availability_lists_loans_before_reservations_with_the_same_dates()
    {
        var staff = await app.CreateMemberAsync("staff");
        var other = await app.CreateMemberAsync();
        await app.WalkInAsync(staff, _tool.Id, _member.Id, "2030-03-03");
        await app.ReserveAsync(other, _tool.Id, "2030-03-03", "2030-03-05");
        await app.SetClockAsync(new DateTime(2030, 3, 3, 9, 0, 0, DateTimeKind.Utc)); // the loan is now overdue

        var wide = await (await app.Admin().GetAsync($"/tools/{_tool.Id}/availability?from=2030-02-27&to=2030-03-10")).ReadJsonAsync();
        var tie = await (await app.Admin().GetAsync($"/tools/{_tool.Id}/availability?from=2030-03-03&to=2030-03-04")).ReadJsonAsync();

        static IEnumerable<(string?, string?, string?)> Busy(System.Text.Json.JsonElement body) =>
            body.GetProperty("busy").EnumerateArray()
                .Select(b => (b.GetProperty("from").GetString(), b.GetProperty("to").GetString(), b.GetProperty("kind").GetString()));
        Assert.Equal([("2030-03-01", "2030-03-04", "loan"), ("2030-03-03", "2030-03-05", "reservation")], Busy(wide));
        Assert.Equal([("2030-03-03", "2030-03-04", "loan"), ("2030-03-03", "2030-03-04", "reservation")], Busy(tie));
    }

    [Fact]
    public async Task A_tool_on_loan_is_in_use_and_cannot_be_retired()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.WalkInAsync(staff, _tool.Id, _member.Id, "2030-03-04");
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/tools/{_tool.Id}");
        request.Headers.TryAddWithoutValidation("If-Match", _tool.ETag);

        await (await app.Admin().SendAsync(request)).ShouldBeProblemAsync(409, "tool-in-use");
    }

    [Theory]
    [InlineData("2030-03-02", "2030-03-03", false)]
    [InlineData("2030-03-04", "2030-03-05", true)]
    public async Task The_availability_filter_excludes_tools_on_loan(string from, string to, bool listed)
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.WalkInAsync(staff, _tool.Id, _member.Id, "2030-03-04");

        var body = await (await app.Admin().GetAsync($"/tools?availableFrom={from}&availableTo={to}")).ReadJsonAsync();

        var ids = body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString());
        Assert.Equal(listed, ids.Contains(_tool.Id));
    }

    [Fact]
    public async Task Availability_still_lists_the_intervals_of_a_broken_tool()
    {
        await app.ReserveAsync(_member, _tool.Id, "2030-03-05", "2030-03-08");
        await app.PatchToolAsync(_tool.Id, """{"condition":"broken"}""");

        var body = await (await app.Admin().GetAsync($"/tools/{_tool.Id}/availability?from=2030-03-01&to=2030-03-10")).ReadJsonAsync();

        var busy = Assert.Single(body.GetProperty("busy").EnumerateArray());
        Assert.Equal("2030-03-05", busy.GetProperty("from").GetString());
    }

    [Fact]
    public async Task A_checked_out_reservation_stops_blocking_once_its_loan_is_returned()
    {
        var staff = await app.CreateMemberAsync("staff");
        var reservationId = await app.ReserveAsync(_member, _tool.Id, "2030-03-01", "2030-03-06");
        var loanId = await app.CheckOutAsync(staff, reservationId);
        // Returned the same day, so the reservation still starts today or later.
        Assert.Equal(200, (int)(await app.As(staff).PostAsJsonAsync($"/loans/{loanId}/return", new { condition = "good" })).StatusCode);

        var body = await (await app.Admin().GetAsync($"/tools/{_tool.Id}/availability?from=2030-03-01&to=2030-03-06")).ReadJsonAsync();

        Assert.Empty(body.GetProperty("busy").EnumerateArray());
        await app.ReserveAsync(await app.CreateMemberAsync(), _tool.Id, "2030-03-01", "2030-03-05");
        var reservation = await (await app.Admin().GetAsync($"/reservations/{reservationId}")).ReadJsonAsync();
        Assert.Equal("checked-out", reservation.GetProperty("status").GetString());
        Assert.Equal(loanId, reservation.GetProperty("loanId").GetString());
    }

    [Fact]
    public async Task An_availability_search_may_be_any_length_and_in_the_past()
    {
        // TOOL-7 (v0.9 C-5): no limit beyond a valid, ordered pair; TOOL-8's 1–90 days is for the availability endpoint only.
        await app.ReserveAsync(_member, _tool.Id, "2030-03-05", "2030-03-08");

        async Task<List<string>> AvailableAsync(string from, string to) =>
            (await (await app.Admin().GetAsync($"/tools?availableFrom={from}&availableTo={to}")).ReadJsonAsync())
                .GetProperty("items").EnumerateArray().Select(t => t.GetProperty("id").GetString()!).ToList();

        Assert.DoesNotContain(_tool.Id, await AvailableAsync("2029-01-01", "2031-06-01")); // 881 days, overlapping
        Assert.Contains(_tool.Id, await AvailableAsync("2020-01-01", "2020-01-02"));       // in the past
        Assert.Contains(_tool.Id, await AvailableAsync("2030-03-08", "2030-12-31"));       // 298 days, after it
    }
}
