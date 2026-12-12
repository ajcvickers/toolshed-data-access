using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

public class ReservationCreateTests(ApiFixture fixture) : ReservationTestBase(fixture)
{
    private Task<HttpResponseMessage> PostAsync(string key, object body) => Api.PostAsync("/reservations", key, body);

    [Fact]
    public async Task RES1_member_reserves_for_self()
    {
        var toolId = await ToolAsync(new { dailyFeeCents = 300 });
        var (memberId, key) = await Api.CreateMemberAsync();

        var response = await PostAsync(key, new { toolId, startDate = Day(1), endDate = Day(4) });

        Assert.Equal(201, (int)response.StatusCode);
        var reservation = await ApiClient.JsonAsync(response);
        Assert.Equal($"/reservations/{ApiClient.Id(reservation)}", response.Headers.Location!.OriginalString);
        Assert.Equal(toolId, reservation.GetProperty("toolId").GetString());
        Assert.Equal(memberId, reservation.GetProperty("memberId").GetString());
        Assert.Equal(Day(1), reservation.GetProperty("startDate").GetString());
        Assert.Equal(Day(4), reservation.GetProperty("endDate").GetString());
        Assert.Equal(300, reservation.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal("reserved", reservation.GetProperty("status").GetString());
        Assert.Equal("2030-03-01T10:00:0", reservation.GetProperty("createdAt").GetString()![..18]);
        Assert.Equal(JsonValueKind.Null, reservation.GetProperty("loanId").ValueKind);
    }

    [Fact]
    public async Task RES1_null_memberId_defaults_to_caller_and_own_id_is_allowed()
    {
        var toolId = await ToolAsync();
        var (memberId, key) = await Api.CreateMemberAsync();

        var a = await PostAsync(key, new { toolId, startDate = Day(1), endDate = Day(2), memberId = (string?)null });
        var b = await PostAsync(key, new { toolId, startDate = Day(2), endDate = Day(3), memberId });

        Assert.Equal(memberId, (await ApiClient.JsonAsync(a)).GetProperty("memberId").GetString());
        Assert.Equal(201, (int)b.StatusCode);
    }

    [Theory]
    [InlineData("\"someone-else\"")]
    [InlineData("5")]
    [InlineData("{}")]
    public async Task RES1_member_naming_another_member_is_403_before_existence_check(string memberIdJson)
    {
        var toolId = await ToolAsync();
        var (_, key) = await Api.CreateMemberAsync();

        var response = await Api.PostAsync("/reservations", key,
            rawBody: $$"""{"toolId": "{{toolId}}", "startDate": "x", "memberId": {{memberIdJson}}}""");

        await Problem.AssertAsync(response, 403, "forbidden");
    }

    [Fact]
    public async Task RES1_staff_books_for_a_member()
    {
        var toolId = await ToolAsync();
        var (memberId, _) = await Api.CreateMemberAsync();
        var (_, staffKey) = await Api.CreateMemberAsync("staff");

        var reservation = await Api.ReserveAsync(staffKey, toolId, Day(1), Day(2), memberId);

        Assert.Equal(memberId, reservation.GetProperty("memberId").GetString());
    }

    [Fact]
    public async Task AUTH4_suspended_caller_cannot_reserve()
    {
        var toolId = await ToolAsync();
        var (memberId, key) = await Api.CreateMemberAsync();
        await Api.SuspendAsync(memberId);

        await Problem.AssertAsync(await PostAsync(key, new { toolId, startDate = Day(1), endDate = Day(2) }), 403, "member-suspended");
    }

    [Theory]
    [InlineData(-1, 1, "startDate")]
    [InlineData(61, 62, "startDate")]
    [InlineData(1, 1, "endDate")]
    [InlineData(1, 0, "endDate")]
    [InlineData(1, 16, "endDate")]
    [InlineData(-1, -1, "startDate", "endDate")]
    public async Task RES2_date_rules(int start, int end, params string[] keys)
    {
        var toolId = await ToolAsync();

        await Problem.AssertValidationAsync(
            await PostAsync(ApiClient.AdminKey, new { toolId, startDate = Day(start), endDate = Day(end) }), keys);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(60, 74)]
    public async Task RES2_boundaries_are_inclusive(int start, int end)
    {
        var toolId = await ToolAsync();

        Assert.Equal(201, (int)(await PostAsync(ApiClient.AdminKey, new { toolId, startDate = Day(start), endDate = Day(end) })).StatusCode);
    }

    [Fact]
    public async Task RES2_missing_end_date_keys_only_endDate()
    {
        var toolId = await ToolAsync();

        await Problem.AssertValidationAsync(await PostAsync(ApiClient.AdminKey, new { toolId, startDate = Day(1) }), "endDate");
        await Problem.AssertValidationAsync(await PostAsync(ApiClient.AdminKey, new { toolId, endDate = Day(1) }), "startDate");
    }

    [Fact]
    public async Task RES2_unparseable_date_is_keyed_alone()
    {
        var toolId = await ToolAsync();

        await Problem.AssertValidationAsync(
            await PostAsync(ApiClient.AdminKey, new { toolId, startDate = "2030-02-30", endDate = Day(1) }), "startDate");
    }

    [Fact]
    public async Task RES2_unknown_tool_and_member_are_validation_errors()
    {
        var response = await PostAsync(ApiClient.AdminKey,
            new { toolId = "nope", memberId = "nobody", startDate = Day(1), endDate = Day(2) });

        await Problem.AssertValidationAsync(response, "toolId", "memberId");
    }

    [Fact]
    public async Task RES2_missing_everything()
    {
        await Problem.AssertValidationAsync(await Api.PostAsync("/reservations", ApiClient.AdminKey, rawBody: """{"toolId": 7}"""),
            "toolId", "startDate", "endDate");
    }

    [Theory]
    [InlineData("retired")]
    [InlineData("broken")]
    public async Task RES3_rule1_unavailable_tool(string state)
    {
        var toolId = await ToolAsync(state == "broken" ? new { condition = "broken" } : null);
        if (state == "retired")
            await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey, ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));
        var (memberId, _) = await Api.CreateMemberAsync();
        await Api.SuspendAsync(memberId);

        // Rule 1 is checked before rule 2 (the member is suspended too).
        await Problem.AssertAsync(await PostAsync(ApiClient.AdminKey, new { toolId, memberId, startDate = Day(1), endDate = Day(2) }),
            409, "tool-unavailable");
    }

    [Fact]
    public async Task RES3_rule2_suspended_target_member_is_403_member_suspended()
    {
        var toolId = await ToolAsync();
        var (memberId, _) = await Api.CreateMemberAsync();
        await Api.SuspendAsync(memberId);

        await Problem.AssertAsync(await PostAsync(ApiClient.AdminKey, new { toolId, memberId, startDate = Day(1), endDate = Day(2) }),
            403, "member-suspended");
    }

    [Fact]
    public async Task RES3_rule4_three_active_items_is_the_limit()
    {
        var (_, key) = await Api.CreateMemberAsync();
        for (var i = 0; i < 3; i++) await Api.ReserveAsync(key, await ToolAsync(), Day(1), Day(2));
        var toolId = await ToolAsync();

        await Problem.AssertAsync(await PostAsync(key, new { toolId, startDate = Day(1), endDate = Day(2) }), 409, "active-limit-exceeded");
    }

    [Fact]
    public async Task RES3_rule5_overlap_is_409_and_half_open_ranges_do_not_overlap()
    {
        var toolId = await ToolAsync();
        await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(3), Day(6));

        await Problem.AssertAsync(await PostAsync(ApiClient.AdminKey, new { toolId, startDate = Day(5), endDate = Day(7) }), 409, "reservation-conflict");
        await Problem.AssertAsync(await PostAsync(ApiClient.AdminKey, new { toolId, startDate = Day(1), endDate = Day(4) }), 409, "reservation-conflict");
        Assert.Equal(201, (int)(await PostAsync(ApiClient.AdminKey, new { toolId, startDate = Day(6), endDate = Day(8) })).StatusCode);
        Assert.Equal(201, (int)(await PostAsync(ApiClient.AdminKey, new { toolId, startDate = Day(1), endDate = Day(3) })).StatusCode);
    }

    [Fact]
    public async Task RES4_burst_for_the_same_tool_and_range_one_wins()
    {
        var toolId = await ToolAsync();
        var keys = new List<string>();
        for (var i = 0; i < 12; i++) keys.Add((await Api.CreateMemberAsync()).Key);

        var responses = await Task.WhenAll(keys.Select(k => PostAsync(k, new { toolId, startDate = Day(2), endDate = Day(5) })));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var r in responses.Where(r => (int)r.StatusCode != 201))
            await Problem.AssertAsync(r, 409, "reservation-conflict");
    }

    [Fact]
    public async Task RES4_burst_for_the_same_member_respects_active_limit()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var tools = new List<string>();
        for (var i = 0; i < 8; i++) tools.Add(await ToolAsync());

        var responses = await Task.WhenAll(tools.Select(t => PostAsync(key, new { toolId = t, startDate = Day(1), endDate = Day(2) })));

        Assert.Equal(3, responses.Count(r => (int)r.StatusCode == 201));
        foreach (var r in responses.Where(r => (int)r.StatusCode != 201))
            await Problem.AssertAsync(r, 409, "active-limit-exceeded");
        Assert.Equal(3, (await AllAsync($"/reservations?memberId={memberId}")).Count);
    }

    [Fact]
    public async Task RES9_owner_or_staff_can_read_others_get_404()
    {
        var toolId = await ToolAsync();
        var (_, ownerKey) = await Api.CreateMemberAsync();
        var (_, otherKey) = await Api.CreateMemberAsync();
        var (_, staffKey) = await Api.CreateMemberAsync("staff");
        var id = ApiClient.Id(await Api.ReserveAsync(ownerKey, toolId, Day(1), Day(2)));

        Assert.Equal(200, (int)(await Api.GetAsync($"/reservations/{id}", ownerKey)).StatusCode);
        Assert.Equal(200, (int)(await Api.GetAsync($"/reservations/{id}", staffKey)).StatusCode);
        await Problem.AssertAsync(await Api.GetAsync($"/reservations/{id}", otherKey), 404, "not-found");
        await Problem.AssertAsync(await Api.GetAsync("/reservations/missing", staffKey), 404, "not-found");
    }

    [Fact]
    public async Task FEE1_reservation_keeps_the_fee_from_creation()
    {
        var toolId = await ToolAsync(new { dailyFeeCents = 300 });
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(1), Day(2)));

        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { dailyFeeCents = 999 },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));

        Assert.Equal(300, (await Api.GetJsonAsync($"/reservations/{id}")).GetProperty("dailyFeeCents").GetInt64());
    }

    [Fact]
    public async Task TOOL5_tool_with_reserved_reservation_is_in_use_until_cancelled()
    {
        var toolId = await ToolAsync();
        var id = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(1), Day(2)));

        await Problem.AssertAsync(await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey,
            ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}"))), 409, "tool-in-use");

        await ApiClient.ExpectAsync(await Api.PostAsync($"/reservations/{id}/cancel", ApiClient.AdminKey), 200);
        Assert.Equal(204, (int)(await Api.DeleteAsync($"/tools/{toolId}", ApiClient.AdminKey,
            ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")))).StatusCode);
    }
}
