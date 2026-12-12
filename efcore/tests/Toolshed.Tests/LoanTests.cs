using System.Text.Json;
using Toolshed.Tests.Support;
using static Toolshed.Tests.Support.ApiHelpers;

namespace Toolshed.Tests;

public class LoanTests(ApiFixture fixture) : ApiTest(fixture)
{
    // The clock starts at 2026-03-01T10:00:00Z, so today is 2026-03-01.

    private async Task MakeBrokenAsync(NewTool tool)
    {
        var etag = (await Api.Get($"/tools/{tool.Id}")).ETag;
        Assert.Equal(200, (await Api.Patch($"/tools/{tool.Id}", new { condition = "broken" }, ifMatch: etag)).Status);
    }

    [Fact]
    public async Task LOAN_1_reservation_checkout()
    {
        var m = await Api.NewMemberAsync(displayName: "Pat");
        var t = await Api.NewToolAsync(new { name = "Drill", assetTag = "PWR-0042", depositCents = 5000 });
        var reservationId = await Api.ReserveOk(t.Id, "2026-03-01", "2026-03-04", m.Key);
        var s = await Api.NewMemberAsync("staff");

        var r = await Api.Post("/loans", new { reservationId, toolId = "ignored" }, key: s.Key);
        Assert.Equal(201, r.Status);
        var loanId = r.Str("id");
        Assert.Equal($"/loans/{loanId}", r.Location);
        Assert.Equal(t.Id, r.Json.GetProperty("tool").GetProperty("id").GetString());
        Assert.Equal("PWR-0042", r.Json.GetProperty("tool").GetProperty("assetTag").GetString());
        Assert.Equal("Drill", r.Json.GetProperty("tool").GetProperty("name").GetString());
        Assert.Equal(m.Id, r.Json.GetProperty("member").GetProperty("id").GetString());
        Assert.Equal("Pat", r.Json.GetProperty("member").GetProperty("displayName").GetString());
        Assert.Equal(reservationId, r.Str("reservationId"));
        Assert.Equal("2026-03-01", r.Str("checkoutDate"));
        Assert.Equal("2026-03-04", r.Str("dueDate"));
        Assert.Equal(JsonValueKind.Null, r.Json.GetProperty("returnedDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.Json.GetProperty("returnCondition").ValueKind);
        Assert.Equal(300, r.Long("dailyFeeCents"));
        Assert.Equal(5000, r.Long("depositCents"));
        Assert.Equal("held", r.Str("depositStatus"));
        Assert.Equal("active", r.Str("status"));

        var reservation = await Api.Get($"/reservations/{reservationId}");
        Assert.Equal("checked-out", reservation.Str("status"));
        Assert.Equal(loanId, reservation.Str("loanId"));
        Assert.Equal(900, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task LOAN_1_wrong_day_invalid_state()
    {
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-05", "2026-03-06");
        Assert.Equal("invalid-state", (await Api.Post("/loans", new { reservationId })).ProblemType);
    }

    [Fact]
    public async Task LOAN_1_cancelled_reservation_invalid_state()
    {
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-01", "2026-03-06");
        await Api.Post($"/reservations/{reservationId}/cancel");
        Assert.Equal("invalid-state", (await Api.Post("/loans", new { reservationId })).ProblemType);
    }

    [Fact]
    public async Task LOAN_1_broken_tool_unavailable_for_checkout()
    {
        var t = await Api.NewToolAsync();
        var reservationId = await Api.ReserveOk(t.Id, "2026-03-01", "2026-03-03");
        await Api.Patch($"/tools/{t.Id}", new { condition = "broken" }, ifMatch: t.ETag);
        Assert.Equal("tool-unavailable", (await Api.Post("/loans", new { reservationId })).ProblemType);
    }

    [Fact]
    public async Task LOAN_1_reservation_id_any_type()
    {
        Assert.Equal(["reservationId"], (await Api.Post("/loans", new { reservationId = 5 })).ErrorKeys);
        Assert.Equal(["reservationId"], (await Api.Post("/loans", new { reservationId = "nope", toolId = 3 })).ErrorKeys);
        Assert.Equal(["reservationId"], (await Api.Post("/loans", new { reservationId = new { } })).ErrorKeys);
    }

    [Fact]
    public async Task LOAN_1_walk_in_form()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var r = await Api.Post("/loans", new { toolId = t.Id, memberId = m.Id, dueDate = "2026-03-08", reservationId = (string?)null });
        Assert.Equal(201, r.Status);
        Assert.Equal(JsonValueKind.Null, r.Json.GetProperty("reservationId").ValueKind);
        Assert.Equal("2026-03-01", r.Str("checkoutDate"));
        Assert.Equal(7 * 300, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task LOAN_1_walk_in_due_rules()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        Assert.Equal(["dueDate"], (await Api.WalkIn(t.Id, m.Id, "2026-03-01")).ErrorKeys);
        Assert.Equal(["dueDate"], (await Api.WalkIn(t.Id, m.Id, "2026-03-16")).ErrorKeys);
        Assert.Equal(201, (await Api.WalkIn(t.Id, m.Id, "2026-03-15")).Status);
        Assert.Equal(["dueDate", "memberId", "toolId"], (await Api.Post("/loans", new { })).ErrorKeys);
        Assert.Equal(["memberId", "toolId"], (await Api.WalkIn("nope", "nobody", "2026-03-03")).ErrorKeys);
    }

    [Fact]
    public async Task LOAN_1_walk_in_tool_on_loan_unavailable()
    {
        var t = await Api.NewToolAsync();
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        Assert.Equal("tool-unavailable", (await Api.WalkIn(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-02")).ProblemType);
    }

    [Fact]
    public async Task LOAN_1_walk_in_rules_follow_RES_3()
    {
        var suspended = await Api.NewMemberAsync();
        await Api.SuspendAsync(suspended.Id);
        Assert.Equal("member-suspended", (await Api.WalkIn((await Api.NewToolAsync()).Id, suspended.Id, "2026-03-03")).ProblemType);

        var t = await Api.NewToolAsync();
        await Api.ReserveOk(t.Id, "2026-03-02", "2026-03-04");
        Assert.Equal("reservation-conflict", (await Api.WalkIn(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-03")).ProblemType);
        Assert.Equal(201, (await Api.WalkIn(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-02")).Status);
    }

    [Fact]
    public async Task LOAN_1_walk_in_conflicts_with_the_members_own_reservation()
    {
        // v0.9 C-8: the member's own reserved reservation blocks a walk-in too; staff check it out with the reservation form.
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var reservationId = await Api.ReserveOk(t.Id, "2026-03-02", "2026-03-04", m.Key);
        Assert.Equal("reservation-conflict", (await Api.WalkIn(t.Id, m.Id, "2026-03-03")).ProblemType);
        await Api.SetClockAsync("2026-03-02T09:00:00Z");
        Assert.Equal("reservation-conflict", (await Api.WalkIn(t.Id, m.Id, "2026-03-03")).ProblemType);
        Assert.Equal(201, (await Api.Post("/loans", new { reservationId })).Status);
    }

    [Fact]
    public async Task LOAN_1_concurrent_checkout_one_wins()
    {
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-01", "2026-03-03");
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Api.Post("/loans", new { reservationId })));
        Assert.Single(results, r => r.Status == 201);
        Assert.All(results.Where(r => r.Status != 201), r => Assert.Equal("invalid-state", r.ProblemType));
    }

    [Fact]
    public async Task LOAN_1_cancel_vs_checkout_one_wins()
    {
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-01", "2026-03-03");
        var results = await Task.WhenAll(
            Api.Post($"/reservations/{reservationId}/cancel"),
            Api.Post("/loans", new { reservationId }),
            Api.Post($"/reservations/{reservationId}/cancel"),
            Api.Post("/loans", new { reservationId }));
        Assert.Single(results, r => r.Status is 200 or 201);
        Assert.All(results.Where(r => r.Status is not (200 or 201)), r => Assert.Equal("invalid-state", r.ProblemType));
    }

    [Fact]
    public async Task LOAN_1_concurrent_walk_ins_same_tool_one_wins()
    {
        var t = await Api.NewToolAsync();
        var members = new List<NewMember>();
        for (var i = 0; i < 6; i++) members.Add(await Api.NewMemberAsync());
        var results = await Task.WhenAll(members.Select(m => Api.WalkIn(t.Id, m.Id, "2026-03-03")));
        Assert.Single(results, r => r.Status == 201);
        Assert.All(results.Where(r => r.Status != 201), r => Assert.Contains(r.ProblemType, new[] { "tool-unavailable", "reservation-conflict" }));
    }

    [Fact]
    public async Task LOAN_1_member_forbidden()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Post("/loans", new { }, key: m.Key)).ProblemType);
    }

    [Fact]
    public async Task LOAN_1_checkout_is_refused_while_the_tool_is_still_on_loan()
    {
        var t = await Api.NewToolAsync();
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        var reservationId = await Api.ReserveOk(t.Id, "2026-03-03", "2026-03-05", memberId: (await Api.NewMemberAsync()).Id);
        await Api.SetClockAsync("2026-03-03T09:00:00Z");
        Assert.Equal("tool-unavailable", (await Api.Post("/loans", new { reservationId })).ProblemType);
    }

    [Fact]
    public async Task LOAN_1_checkout_does_not_recheck_suspension_balance_or_active_limit()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var reservationId = await Api.ReserveOk(t.Id, "2026-03-01", "2026-03-02", m.Key);
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-05", "2026-03-06", m.Key);
        await Api.WalkInOk((await Api.NewToolAsync(new { dailyFeeCents = 5001 })).Id, m.Id, "2026-03-02");
        await Api.SuspendAsync(m.Id);
        Assert.True(await Api.BalanceAsync(m.Id) > 5000);
        var r = await Api.Post("/loans", new { reservationId });
        Assert.Equal(201, r.Status);
        Assert.Equal("2026-03-02", r.Str("dueDate"));
    }

    [Fact]
    public async Task LOAN_1_walk_in_retired_or_broken_tool_is_unavailable()
    {
        var m = await Api.NewMemberAsync();
        var broken = await Api.NewToolAsync();
        await MakeBrokenAsync(broken);
        Assert.Equal("tool-unavailable", (await Api.WalkIn(broken.Id, m.Id, "2026-03-02")).ProblemType);
        var retired = await Api.NewToolAsync();
        Assert.Equal(204, (await Api.Delete($"/tools/{retired.Id}", ifMatch: retired.ETag)).Status);
        Assert.Equal("tool-unavailable", (await Api.WalkIn(retired.Id, m.Id, "2026-03-02")).ProblemType);
    }

    [Fact]
    public async Task LOAN_1_walk_in_tool_on_loan_comes_before_member_suspended()
    {
        var t = await Api.NewToolAsync();
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        var suspended = await Api.NewMemberAsync();
        await Api.SuspendAsync(suspended.Id);
        Assert.Equal("tool-unavailable", (await Api.WalkIn(t.Id, suspended.Id, "2026-03-02")).ProblemType);
        Assert.Equal("member-suspended", (await Api.WalkIn((await Api.NewToolAsync()).Id, suspended.Id, "2026-03-02")).ProblemType);
    }

    [Fact]
    public async Task LOAN_1_walk_in_applies_balance_and_active_limits()
    {
        var owing = await Api.NewMemberAsync();
        await Api.WalkInOk((await Api.NewToolAsync(new { dailyFeeCents = 5001 })).Id, owing.Id, "2026-03-02");
        Assert.Equal("balance-limit-exceeded", (await Api.WalkIn((await Api.NewToolAsync()).Id, owing.Id, "2026-03-02")).ProblemType);

        var busy = await Api.NewMemberAsync();
        for (var i = 0; i < 3; i++) await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", busy.Key);
        Assert.Equal("active-limit-exceeded", (await Api.WalkIn((await Api.NewToolAsync()).Id, busy.Id, "2026-03-02")).ProblemType);
    }

    [Fact]
    public async Task LOAN_4_return_on_time()
    {
        var t = await Api.NewToolAsync();
        var loanId = await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-04");
        await Api.SetClockAsync("2026-03-03T12:00:00Z");
        var r = await Api.Return(loanId, "worn");
        Assert.Equal(200, r.Status);
        Assert.Equal("2026-03-03", r.Str("returnedDate"));
        Assert.Equal("worn", r.Str("returnCondition"));
        Assert.Equal("returned", r.Str("status"));
        Assert.Equal("released", r.Str("depositStatus"));
        var tool = await Api.Get($"/tools/{t.Id}");
        Assert.Equal("worn", tool.Str("condition"));
        Assert.NotEqual(t.ETag, tool.ETag);
    }

    [Fact]
    public async Task LOAN_4_return_same_condition_keeps_tool_etag()
    {
        var t = await Api.NewToolAsync();
        var loanId = await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-04");
        Assert.Equal(200, (await Api.Return(loanId, "good")).Status);
        Assert.Equal(t.ETag, (await Api.Get($"/tools/{t.Id}")).ETag);
    }

    [Fact]
    public async Task LOAN_4_return_late_broken()
    {
        var m = await Api.NewMemberAsync();
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-04");
        await Api.SetClockAsync("2026-03-07T09:00:00Z");
        var r = await Api.Return(loanId, "broken");
        Assert.Equal("forfeited", r.Str("depositStatus"));
        Assert.Equal(900 + 2 * 300 * 3, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task LOAN_4_second_return_invalid_state()
    {
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, (await Api.NewMemberAsync()).Id, "2026-03-04");
        await Api.Return(loanId);
        Assert.Equal("invalid-state", (await Api.Return(loanId)).ProblemType);
    }

    [Fact]
    public async Task LOAN_4_concurrent_returns_one_wins()
    {
        var m = await Api.NewMemberAsync();
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-02");
        await Api.SetClockAsync("2026-03-04T00:00:00Z");
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Api.Return(loanId)));
        Assert.Single(results, r => r.Status == 200);
        Assert.All(results.Where(r => r.Status != 200), r => Assert.Equal("invalid-state", r.ProblemType));
        Assert.Equal(300 + 2 * 300 * 2, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task LOAN_4_member_own_403_other_404()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-04");
        Assert.Equal("forbidden", (await Api.Return(loanId, key: m.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Return(loanId, key: other.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Return("nope")).ProblemType);
    }

    [Fact]
    public async Task LOAN_4_condition_validation()
    {
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, (await Api.NewMemberAsync()).Id, "2026-03-04");
        Assert.Equal(["condition"], (await Api.Post($"/loans/{loanId}/return", new { })).ErrorKeys);
        Assert.Equal(["condition"], (await Api.Return(loanId, "Bad")).ErrorKeys);
    }

    [Fact]
    public async Task LOAN_4_return_on_the_due_date_has_no_late_fee()
    {
        var m = await Api.NewMemberAsync();
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-03");
        await Api.SetClockAsync("2026-03-03T23:00:00Z");
        Assert.Equal(200, (await Api.Return(loanId)).Status);
        Assert.Equal(["rental-fee"], Types(await Api.EntriesAsync(m.Id)));
    }

    [Fact]
    public async Task LOAN_4_validation_comes_before_invalid_state()
    {
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        Assert.Equal(200, (await Api.Return(loanId)).Status);
        var r = await Api.Post($"/loans/{loanId}/return", new { condition = "shiny" });
        Assert.Equal("validation", r.ProblemType);
        Assert.Equal(["condition"], r.ErrorKeys);
        Assert.Equal("invalid-state", (await Api.Return(loanId)).ProblemType);
    }

    [Fact]
    public async Task LOAN_4_suspended_staff_caller_gets_member_suspended()
    {
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        var staff = await Api.NewMemberAsync(role: "staff");
        await Api.SuspendAsync(staff.Id);
        Assert.Equal("member-suspended", (await Api.Return(loanId, key: staff.Key)).ProblemType);
    }

    [Fact]
    public async Task LOAN_5_visibility()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-04");
        Assert.Equal(200, (await Api.Get($"/loans/{loanId}", key: m.Key)).Status);
        Assert.Equal(404, (await Api.Get($"/loans/{loanId}", key: other.Key)).Status);
        Assert.Equal(404, (await Api.Get("/loans/nope")).Status);
    }

    [Fact]
    public async Task LOAN_5_embedded_summaries_are_current()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var loanId = await Api.WalkInOk(t.Id, m.Id, "2026-03-04");
        await Api.Patch($"/tools/{t.Id}", new { name = "Renamed" }, ifMatch: t.ETag);
        await Api.Patch($"/members/{m.Id}", new { displayName = "New Name" }, ifMatch: m.ETag);
        var loan = await Api.Get($"/loans/{loanId}");
        Assert.Equal("Renamed", loan.Json.GetProperty("tool").GetProperty("name").GetString());
        Assert.Equal("New Name", loan.Json.GetProperty("member").GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task LOAN_6_list_filters_and_sort()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var t1 = await Api.NewToolAsync();
        var t2 = await Api.NewToolAsync();
        var first = await Api.WalkInOk(t1.Id, m.Id, "2026-03-03");
        await Api.SetClockAsync("2026-03-02T10:00:00Z");
        var second = await Api.WalkInOk(t2.Id, other.Id, "2026-03-03");
        await Api.SetClockAsync("2026-03-04T10:00:00Z");
        await Api.Return(second);

        Assert.Equal([second, first], (await Api.Get("/loans")).Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Equal([first], (await Api.Get("/loans?status=active")).Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Equal([first], (await Api.Get("/loans?overdue=true")).Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Equal(2, (await Api.Get("/loans?overdue=false")).Items.Length);
        Assert.Equal([second], (await Api.Get($"/loans?memberId={other.Id}")).Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Equal([first], (await Api.Get($"/loans?toolId={t1.Id}")).Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Equal([first], (await Api.Get("/loans", key: m.Key)).Items.Select(i => i.GetProperty("id").GetString()));
        Assert.Empty((await Api.Get($"/loans?memberId={other.Id}", key: m.Key)).Items);
        Assert.Equal(["overdue", "status"], (await Api.Get("/loans?overdue=yes&status=late")).ErrorKeys);
        Assert.Equal(["toolId"], (await Api.Get("/loans?toolId=a&toolId=b")).ErrorKeys);
    }

    [Fact]
    public async Task LOAN_6_pagination_and_overdue_false_cursor()
    {
        for (var i = 0; i < 3; i++) await Api.WalkInOk((await Api.NewToolAsync()).Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        var first = await Api.Get("/loans?limit=2");
        Assert.Equal(2, first.Items.Length);
        var second = await Api.Get($"/loans?limit=2&overdue=false&cursor={first.NextCursor}");
        Assert.Equal(200, second.Status);
        Assert.Single(second.Items);
        Assert.Null(second.NextCursor);
        Assert.Equal("invalid-cursor", (await Api.Get($"/loans?overdue=true&cursor={first.NextCursor}")).ProblemType);
    }

    [Fact]
    public async Task LOAN_6_overdue_excludes_a_loan_due_today()
    {
        var m = await Api.NewMemberAsync();
        var dueToday = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-03");
        var overdue = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-02");
        await Api.SetClockAsync("2026-03-03T10:00:00Z");
        var ids = (await Api.Get($"/loans?memberId={m.Id}&overdue=true")).Items.Select(i => i.GetProperty("id").GetString()!).ToArray();
        Assert.Equal([overdue], ids);
        Assert.DoesNotContain(dueToday, ids);
    }

    [Fact]
    public async Task LOAN_6_same_checkout_date_is_ordered_by_id()
    {
        var m = await Api.NewMemberAsync();
        var ids = new List<string>();
        for (var i = 0; i < 3; i++) ids.Add(await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-03"));
        var listed = (await Api.Get($"/loans?memberId={m.Id}")).Items.Select(i => i.GetProperty("id").GetString()!).ToArray();
        Assert.Equal(ids.Order(StringComparer.Ordinal).ToArray(), listed);
    }

    // Loans: checkoutDate desc then id asc, walked with limit 1 across several dates.
    [Fact]
    public async Task LOAN_6_loans_order_walk()
    {
        var expected = new List<(string Date, string Id)>();
        foreach (var day in new[] { "2026-03-01", "2026-03-02", "2026-03-03" })
        {
            await Api.SetClockAsync(day + "T10:00:00Z");
            for (var i = 0; i < 2; i++)
            {
                var t = await Api.NewToolAsync();
                var id = await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-10");
                expected.Add((day, id));
            }
        }
        var order = expected.OrderByDescending(e => e.Date, StringComparer.Ordinal).ThenBy(e => e.Id, StringComparer.Ordinal).Select(e => e.Id).ToArray();
        Assert.Equal(order, (await Api.Walk("/loans", 1)).ToArray());
        Assert.Equal(order, (await Api.Walk("/loans?status=active", 4)).ToArray());
    }

    [Fact]
    public async Task LOAN_2_checkout_creates_the_loan_posts_the_rental_fee_and_updates_the_reservation()
    {
        var m = await Api.NewMemberAsync();
        var tool = await Api.NewToolAsync(new { dailyFeeCents = 250, depositCents = 4000 });
        var reservation = await Api.ReserveOk(tool.Id, "2026-03-01", "2026-03-05", memberId: m.Id);
        var loan = await Api.Get($"/loans/{await Api.CheckoutOk(reservation)}");

        Assert.Equal("2026-03-01", loan.Str("checkoutDate"));
        Assert.Equal("2026-03-05", loan.Str("dueDate"));
        Assert.Equal(250, loan.Long("dailyFeeCents"));
        Assert.Equal(4000, loan.Long("depositCents"));
        Assert.Equal("held", loan.Str("depositStatus"));
        Assert.Equal(reservation, loan.Str("reservationId"));
        var fee = (await Api.EntriesAsync(m.Id)).Single();
        Assert.Equal("rental-fee", fee.GetProperty("type").GetString());
        Assert.Equal(1000, fee.GetProperty("amountCents").GetInt64()); // 250 × 4 days
        var updated = await Api.Get($"/reservations/{reservation}");
        Assert.Equal("checked-out", updated.Str("status"));
        Assert.Equal(loan.Str("id"), updated.Str("loanId"));
    }

    [Fact]
    public async Task LOAN_3_post_loans_supports_idempotency_key()
    {
        var m = await Api.NewMemberAsync();
        var tool = await Api.NewToolAsync();
        var body = new { toolId = tool.Id, memberId = m.Id, dueDate = "2026-03-03" };
        var first = await Api.Post("/loans", body, idempotencyKey: "loan-3");
        var replay = await Api.Post("/loans", body, idempotencyKey: "loan-3");
        Assert.Equal(201, replay.Status);
        Assert.Equal(first.RawBody, replay.RawBody);
        Assert.Single((await Api.Get($"/loans?memberId={m.Id}")).Json.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task LOAN_2_a_checkout_that_fails_after_saving_leaves_nothing_behind()
    {
        var m = await Api.NewMemberAsync();
        var tool = await Api.NewToolAsync();
        var reservation = await Api.ReserveOk(tool.Id, "2026-03-01", "2026-03-03", memberId: m.Id);
        SaveFaults.Instance.ArmOnce<Toolshed.Api.Data.Loan>(); // fails right after the loan and its fee are written
        Assert.Equal(500, (await Api.Post("/loans", new { reservationId = reservation })).Status);

        Assert.Equal("reserved", (await Api.Get($"/reservations/{reservation}")).Str("status"));
        Assert.Empty((await Api.Get($"/loans?memberId={m.Id}")).Json.GetProperty("items").EnumerateArray());
        Assert.Empty(await Api.EntriesAsync(m.Id));
        Assert.Equal(201, (await Api.Post("/loans", new { reservationId = reservation })).Status); // and it can be retried
    }
}
