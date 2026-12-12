using Toolshed.Tests.Support;

namespace Toolshed.Tests;

public class ReservationTests(ApiFixture fixture) : ApiTest(fixture)
{
    // The clock starts at 2026-03-01T10:00:00Z, so today is 2026-03-01.

    [Fact]
    public async Task RES_1_create_201()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var r = await Api.Reserve(t.Id, "2026-03-10", "2026-03-13", key: m.Key);
        Assert.Equal(201, r.Status);
        var id = r.Str("id");
        Assert.Equal($"/reservations/{id}", r.Location);
        Assert.Equal(t.Id, r.Str("toolId"));
        Assert.Equal(m.Id, r.Str("memberId"));
        Assert.Equal("2026-03-10", r.Str("startDate"));
        Assert.Equal("2026-03-13", r.Str("endDate"));
        Assert.Equal(300, r.Long("dailyFeeCents"));
        Assert.Equal("reserved", r.Str("status"));
        Assert.Equal("2026-03-01T10:00:00Z", r.Str("createdAt"));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, r.Json.GetProperty("loanId").ValueKind);
    }

    [Fact]
    public async Task RES_1_member_other_memberId_forbidden()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        Assert.Equal("forbidden", (await Api.Reserve(t.Id, "2026-03-10", "2026-03-11", m.Key, other.Id)).ProblemType);
        Assert.Equal("forbidden", (await Api.Reserve(t.Id, "2026-03-10", "2026-03-11", m.Key, "nope")).ProblemType);
        var numeric = await Api.Post("/reservations", new { toolId = t.Id, startDate = "x", endDate = "y", memberId = 42 }, key: m.Key);
        Assert.Equal("forbidden", numeric.ProblemType);
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-03-10", "2026-03-11", m.Key, m.Id)).Status);
        var nullMember = await Api.Post("/reservations", new { toolId = t.Id, startDate = "2026-03-11", endDate = "2026-03-12", memberId = (string?)null }, key: m.Key);
        Assert.Equal(m.Id, nullMember.Str("memberId"));
    }

    [Fact]
    public async Task RES_1_staff_books_for_member()
    {
        var s = await Api.NewMemberAsync("staff");
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var r = await Api.Reserve(t.Id, "2026-03-10", "2026-03-11", s.Key, m.Id);
        Assert.Equal(201, r.Status);
        Assert.Equal(m.Id, r.Str("memberId"));
    }

    [Theory]
    [InlineData("2026-02-28", "2026-03-02", "startDate")]
    [InlineData("2026-05-01", "2026-05-02", "startDate")]
    [InlineData("2026-03-10", "2026-03-10", "endDate")]
    [InlineData("2026-03-10", "2026-03-09", "endDate")]
    [InlineData("2026-03-10", "2026-03-25", "endDate")]
    [InlineData("x", "2026-03-10", "startDate")]
    [InlineData("2026-03-10", "2026-02-30", "endDate")]
    public async Task RES_2_date_rules(string start, string end, string key)
    {
        var t = await Api.NewToolAsync();
        var r = await Api.Reserve(t.Id, start, end);
        Assert.Equal(400, r.Status);
        Assert.Equal([key], r.ErrorKeys);
    }

    [Fact]
    public async Task RES_2_boundaries_ok()
    {
        var t = await Api.NewToolAsync();
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-03-01", "2026-03-15")).Status);  // today, 14 days
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-04-30", "2026-05-01")).Status);  // today + 60
    }

    [Fact]
    public async Task RES_2_required_and_unknown_ids()
    {
        var r = await Api.Post("/reservations", new { });
        Assert.Equal(["endDate", "startDate", "toolId"], r.ErrorKeys);
        var unknown = await Api.Post("/reservations", new { toolId = "nope", startDate = "2026-03-10", endDate = "2026-03-11", memberId = "nobody" });
        Assert.Equal(["memberId", "toolId"], unknown.ErrorKeys);
        var wrongType = await Api.Post("/reservations", new { toolId = 5, startDate = "2026-03-10", endDate = "2026-03-11" });
        Assert.Equal(["toolId"], wrongType.ErrorKeys);
    }

    [Fact]
    public async Task RES_3_rule_order()
    {
        var s = await Api.NewMemberAsync("staff");
        var m = await Api.NewMemberAsync();
        await Api.SuspendAsync(m.Id);
        var retired = await Api.NewToolAsync();
        await Api.Delete($"/tools/{retired.Id}", ifMatch: retired.ETag);
        var broken = await Api.NewToolAsync(new { condition = "broken" });
        var ok = await Api.NewToolAsync();

        Assert.Equal("tool-unavailable", (await Api.Reserve(retired.Id, "2026-03-10", "2026-03-11", s.Key, m.Id)).ProblemType);
        Assert.Equal("tool-unavailable", (await Api.Reserve(broken.Id, "2026-03-10", "2026-03-11", s.Key)).ProblemType);
        var suspended = await Api.Reserve(ok.Id, "2026-03-10", "2026-03-11", s.Key, m.Id);
        Assert.Equal(403, suspended.Status);
        Assert.Equal("member-suspended", suspended.ProblemType);
    }

    [Fact]
    public async Task RES_3_active_limit()
    {
        var m = await Api.NewMemberAsync();
        for (var i = 0; i < 3; i++)
            await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", m.Key);
        var r = await Api.Reserve((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", m.Key);
        Assert.Equal("active-limit-exceeded", r.ProblemType);
    }

    [Fact]
    public async Task RES_3_conflict_and_half_open()
    {
        var t = await Api.NewToolAsync();
        await Api.ReserveOk(t.Id, "2026-03-10", "2026-03-13");
        Assert.Equal("reservation-conflict", (await Api.Reserve(t.Id, "2026-03-12", "2026-03-14")).ProblemType);
        Assert.Equal("reservation-conflict", (await Api.Reserve(t.Id, "2026-03-08", "2026-03-11")).ProblemType);
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-03-13", "2026-03-15")).Status);
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-03-08", "2026-03-10")).Status);
    }

    [Fact]
    public async Task RES_3_balance_rule_comes_before_active_limit()
    {
        var m = await Api.NewMemberAsync();
        await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-02");
        await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-02");
        await Api.WalkInOk((await Api.NewToolAsync(new { dailyFeeCents = 5001 })).Id, m.Id, "2026-03-02"); // 3 active, balance 5601
        var r = await Api.Reserve((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", m.Key);
        Assert.Equal("balance-limit-exceeded", r.ProblemType);
    }

    [Fact]
    public async Task RES_3_active_limit_comes_before_conflict()
    {
        var m = await Api.NewMemberAsync();
        for (var i = 0; i < 3; i++) await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", m.Key);
        var taken = await Api.NewToolAsync();
        await Api.ReserveOk(taken.Id, "2026-03-10", "2026-03-11");
        Assert.Equal("active-limit-exceeded", (await Api.Reserve(taken.Id, "2026-03-10", "2026-03-11", m.Key)).ProblemType);
    }

    [Fact]
    public async Task RES_3_balance_limit()
    {
        var m = await Api.NewMemberAsync();
        await Api.WalkInOk((await Api.NewToolAsync(new { dailyFeeCents = 5001 })).Id, m.Id, "2026-03-02");
        var tool = await Api.NewToolAsync();
        Assert.Equal("balance-limit-exceeded", (await Api.Reserve(tool.Id, "2026-03-10", "2026-03-11", m.Key)).ProblemType);
        await Api.Pay(m.Id, 1);
        Assert.Equal(201, (await Api.Reserve(tool.Id, "2026-03-10", "2026-03-11", m.Key)).Status);
    }

    [Fact]
    public async Task RES_3_active_loans_count_toward_limit()
    {
        var m = await Api.NewMemberAsync();
        for (var i = 0; i < 3; i++) await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-03");
        Assert.Equal("active-limit-exceeded", (await Api.Reserve((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", m.Key)).ProblemType);
    }

    [Fact]
    public async Task RES_4_burst_same_tool_one_wins()
    {
        var t = await Api.NewToolAsync();
        var members = new List<NewMember>();
        for (var i = 0; i < 10; i++) members.Add(await Api.NewMemberAsync());
        var results = await Task.WhenAll(members.Select(m => Api.Reserve(t.Id, "2026-03-10", "2026-03-13", m.Key)));
        Assert.Single(results, r => r.Status == 201);
        Assert.All(results.Where(r => r.Status != 201), r => Assert.Equal("reservation-conflict", r.ProblemType));
    }

    [Fact]
    public async Task RES_4_burst_same_member_three_win()
    {
        var m = await Api.NewMemberAsync();
        var tools = new List<NewTool>();
        for (var i = 0; i < 8; i++) tools.Add(await Api.NewToolAsync());
        var results = await Task.WhenAll(tools.Select(t => Api.Reserve(t.Id, "2026-03-10", "2026-03-13", m.Key)));
        Assert.Equal(3, results.Count(r => r.Status == 201));
        Assert.All(results.Where(r => r.Status != 201), r => Assert.Equal("active-limit-exceeded", r.ProblemType));
    }

    [Fact]
    public async Task RES_4_burst_of_walk_ins_and_reservations_for_one_tool_has_one_winner()
    {
        for (var round = 0; round < 5; round++)
        {
            await Api.ResetAsync();
            var t = await Api.NewToolAsync();
            var members = new List<NewMember>();
            for (var i = 0; i < 6; i++) members.Add(await Api.NewMemberAsync());
            var requests = members.Select((m, i) => i % 2 == 0
                ? Api.WalkIn(t.Id, m.Id, "2026-03-03")
                : Api.Reserve(t.Id, "2026-03-01", "2026-03-03", m.Key));
            var results = await Task.WhenAll(requests);
            Assert.Equal(1, results.Count(r => r.Status == 201));
            Assert.All(results.Where(r => r.Status != 201),
                r => Assert.Contains(r.ProblemType, new[] { "tool-unavailable", "reservation-conflict" }));
        }
    }

    [Fact]
    public async Task RES_4_burst_of_walk_ins_and_reservations_for_one_member_has_three_winners()
    {
        for (var round = 0; round < 4; round++)
        {
            await Api.ResetAsync();
            var m = await Api.NewMemberAsync();
            var tools = new List<NewTool>();
            for (var i = 0; i < 8; i++) tools.Add(await Api.NewToolAsync());
            var results = await Task.WhenAll(tools.Select((t, i) => i % 2 == 0
                ? Api.WalkIn(t.Id, m.Id, "2026-03-03")
                : Api.Reserve(t.Id, "2026-03-05", "2026-03-06", m.Key)));
            Assert.Equal(3, results.Count(r => r.Status == 201));
            Assert.All(results.Where(r => r.Status != 201), r => Assert.Equal("active-limit-exceeded", r.ProblemType));
        }
    }

    [Fact]
    public async Task RES_6_loan_due_today_blocks_today_but_not_tomorrow()
    {
        var t = await Api.NewToolAsync();
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-02");
        await Api.SetClockAsync("2026-03-02T10:00:00Z");
        Assert.Equal("reservation-conflict", (await Api.Reserve(t.Id, "2026-03-02", "2026-03-03")).ProblemType);
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-03-03", "2026-03-04")).Status);
    }

    [Fact]
    public async Task RES_6_future_due_loan_allows_a_reservation_starting_on_its_due_date()
    {
        var t = await Api.NewToolAsync();
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-05");
        Assert.Equal("reservation-conflict", (await Api.Reserve(t.Id, "2026-03-04", "2026-03-05")).ProblemType);
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-03-05", "2026-03-06")).Status);
    }

    [Fact]
    public async Task RES_6_overdue_loan_blocks_until_returned()
    {
        var t = await Api.NewToolAsync();
        var loanId = await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        await Api.SetClockAsync("2026-03-05T10:00:00Z");
        Assert.Equal("reservation-conflict", (await Api.Reserve(t.Id, "2026-03-05", "2026-03-06")).ProblemType);
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-03-06", "2026-03-07")).Status);
        await Api.Return(loanId);
        Assert.Equal(201, (await Api.Reserve(t.Id, "2026-03-05", "2026-03-06")).Status);
    }

    [Fact]
    public async Task RES_7_owner_cancel_before_start()
    {
        var m = await Api.NewMemberAsync();
        var id = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-13", m.Key);
        var r = await Api.Post($"/reservations/{id}/cancel", key: m.Key);
        Assert.Equal(200, r.Status);
        Assert.Equal("cancelled", r.Str("status"));
        Assert.Equal("invalid-state", (await Api.Post($"/reservations/{id}/cancel", key: m.Key)).ProblemType);
        Assert.Equal("invalid-state", (await Api.Post($"/reservations/{id}/cancel")).ProblemType);
    }

    [Fact]
    public async Task RES_7_owner_cannot_cancel_on_start_day_staff_can()
    {
        var m = await Api.NewMemberAsync();
        var id = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-13", m.Key);
        await Api.SetClockAsync("2026-03-10T08:00:00Z");
        Assert.Equal("invalid-state", (await Api.Post($"/reservations/{id}/cancel", key: m.Key)).ProblemType);
        Assert.Equal(200, (await Api.Post($"/reservations/{id}/cancel")).Status);
    }

    [Fact]
    public async Task RES_7_staff_can_cancel_their_own_reservation_on_its_start_day()
    {
        // v0.9 C-7: AUTH-3 gives staff everything a member can do, so the owner's start-date rule doesn't apply to them.
        var staff = await Api.NewMemberAsync(role: "staff");
        var id = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-13", staff.Key);
        await Api.SetClockAsync("2026-03-10T08:00:00Z"); // the owner rule would refuse this (RES_7_owner_cannot_cancel_on_start_day)
        var r = await Api.Post($"/reservations/{id}/cancel", key: staff.Key);
        Assert.Equal(200, r.Status);
        Assert.Equal("cancelled", r.Str("status"));
    }

    [Fact]
    public async Task RES_7_other_member_404_and_body_ignored()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var id = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-13", m.Key);
        Assert.Equal("not-found", (await Api.Post($"/reservations/{id}/cancel", key: other.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Post("/reservations/nope/cancel")).ProblemType);
        var withGarbage = await Api.Raw(HttpMethod.Post, $"/reservations/{id}/cancel", "{garbage", m.Key, contentType: "text/plain");
        Assert.Equal(200, withGarbage.Status);
    }

    [Fact]
    public async Task RES_7_concurrent_cancels_one_wins()
    {
        var id = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-13");
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Api.Post($"/reservations/{id}/cancel")));
        Assert.Single(results, r => r.Status == 200);
        Assert.All(results.Where(r => r.Status != 200), r => Assert.Equal("invalid-state", r.ProblemType));
    }

    [Fact]
    public async Task RES_7_suspended_owner_cannot_cancel()
    {
        var m = await Api.NewMemberAsync();
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-05", "2026-03-06", m.Key);
        await Api.SuspendAsync(m.Id);
        Assert.Equal("member-suspended", (await Api.Post($"/reservations/{reservationId}/cancel", key: m.Key)).ProblemType);
    }

    [Fact]
    public async Task RES_7_checked_out_reservation_cannot_be_cancelled()
    {
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-01", "2026-03-02");
        await Api.CheckoutOk(reservationId);
        Assert.Equal("invalid-state", (await Api.Post($"/reservations/{reservationId}/cancel")).ProblemType);
    }

    [Fact]
    public async Task RES_9_visibility()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var s = await Api.NewMemberAsync("staff");
        var id = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-13", m.Key);
        Assert.Equal(200, (await Api.Get($"/reservations/{id}", key: m.Key)).Status);
        Assert.Equal(404, (await Api.Get($"/reservations/{id}", key: other.Key)).Status);
        Assert.Equal(200, (await Api.Get($"/reservations/{id}", key: s.Key)).Status);
        Assert.Equal(404, (await Api.Get("/reservations/nope")).Status);
    }

    [Fact]
    public async Task RES_10_list_member_sees_own_only_sorted()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var t1 = await Api.NewToolAsync();
        var late = await Api.ReserveOk(t1.Id, "2026-03-20", "2026-03-21", m.Key);
        var early = await Api.ReserveOk(t1.Id, "2026-03-05", "2026-03-06", m.Key);
        var others = await Api.ReserveOk(t1.Id, "2026-03-10", "2026-03-11", other.Key);

        var own = await Api.Get("/reservations", key: m.Key);
        Assert.Equal([early, late], own.Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Empty((await Api.Get($"/reservations?memberId={other.Id}", key: m.Key)).Items);
        var all = await Api.Get("/reservations");
        Assert.Equal([early, others, late], all.Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Equal([others], (await Api.Get($"/reservations?memberId={other.Id}")).Items.Select(i => i.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task RES_10_unknown_filter_id_empty_list()
    {
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11");
        Assert.Empty((await Api.Get("/reservations?toolId=nope")).Items);
        Assert.Empty((await Api.Get("/reservations?memberId=")).Items);
        Assert.Equal(["memberId"], (await Api.Get("/reservations?memberId=a&memberId=b")).ErrorKeys);
    }

    [Fact]
    public async Task RES_10_status_filter_and_pagination()
    {
        var tool = await Api.NewToolAsync();
        var ids = new List<string>();
        for (var i = 0; i < 5; i++)
            ids.Add(await Api.ReserveOk(tool.Id, $"2026-03-1{i}", $"2026-03-1{i + 1}", memberId: (await Api.NewMemberAsync()).Id));
        await Api.Post($"/reservations/{ids[1]}/cancel");

        var cancelled = await Api.Get("/reservations?status=cancelled");
        Assert.Equal([ids[1]], cancelled.Items.Select(i => i.GetProperty("id").GetString()));
        var both = await Api.Get("/reservations?status=cancelled&status=reserved");
        Assert.Equal(5, both.Items.Length);
        Assert.Equal(["status"], (await Api.Get("/reservations?status=Reserved")).ErrorKeys);

        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var page = await Api.Get($"/reservations?toolId={tool.Id}&limit=2" + (cursor is null ? "" : "&cursor=" + cursor));
            seen.AddRange(page.Items.Select(i => i.GetProperty("id").GetString()!));
            cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Equal(ids, seen);
    }

    [Fact]
    public async Task RES_5_ranges_are_half_open()
    {
        var tool = await Api.NewToolAsync();
        Assert.Equal(201, (await Api.Reserve(tool.Id, "2026-03-10", "2026-03-13")).Status);
        Assert.Equal(201, (await Api.Reserve(tool.Id, "2026-03-13", "2026-03-14")).Status); // starts the day the first ends
        Assert.Equal(201, (await Api.Reserve(tool.Id, "2026-03-08", "2026-03-10")).Status); // ends the day the first starts
        var other = await Api.NewMemberAsync(); // the admin already holds three active items (RES-3 rule 4)
        Assert.Equal("reservation-conflict", (await Api.Reserve(tool.Id, "2026-03-12", "2026-03-13", other.Key)).ProblemType);
    }
}
