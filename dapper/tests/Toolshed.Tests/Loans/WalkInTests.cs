using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;
using Toolshed.Tests.Tools;

namespace Toolshed.Tests.Loans;

/// <summary>LOAN-1 (walk-in form), LOAN-2 and RES-3 with loans. Today is 2030-03-01.</summary>
public class WalkInTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;
    private TestTool _tool = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
        _tool = await app.CreateToolAsync(dailyFeeCents: 300, depositCents: 5000);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> PostAsync(string json, TestMember? caller = null) =>
        app.As(caller ?? _staff).SendJsonAsync(HttpMethod.Post, "/loans", json);

    private string Body(string due = "2030-03-04", string? toolId = null, string? memberId = null, string extra = "") =>
        $$"""{"toolId":"{{toolId ?? _tool.Id}}","memberId":"{{memberId ?? _member.Id}}","dueDate":"{{due}}"{{extra}}}""";

    [Fact]
    public async Task Staff_lend_a_tool_without_a_reservation()
    {
        var response = await PostAsync(Body());

        Assert.Equal(201, (int)response.StatusCode);
        var loan = await response.ReadJsonAsync();
        Assert.Equal($"/loans/{loan.GetProperty("id").GetString()}", response.Headers.Location?.OriginalString);
        Assert.Equal(JsonValueKind.Null, loan.GetProperty("reservationId").ValueKind);
        Assert.Equal(_tool.Id, loan.GetProperty("tool").GetProperty("id").GetString());
        Assert.Equal(_member.Id, loan.GetProperty("member").GetProperty("id").GetString());
        Assert.Equal("2030-03-01", loan.GetProperty("checkoutDate").GetString());
        Assert.Equal("2030-03-04", loan.GetProperty("dueDate").GetString());
        Assert.Equal(300, loan.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal(5000, loan.GetProperty("depositCents").GetInt64());
        Assert.Equal("held", loan.GetProperty("depositStatus").GetString());
        Assert.Equal("active", loan.GetProperty("status").GetString());
        Assert.Equal(900, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_null_reservation_id_is_a_walk_in()
    {
        var response = await PostAsync(Body(extra: ",\"reservationId\":null"));

        Assert.Equal(201, (int)response.StatusCode);
    }

    [Fact]
    public async Task A_member_cannot_lend_even_with_an_invalid_body()
    {
        var response = await PostAsync("{}", _member);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Every_walk_in_property_is_required()
    {
        var response = await PostAsync("{}");

        await CreateMemberTests.AssertValidationKeysAsync(response, ["toolId", "memberId", "dueDate"]);
    }

    [Theory]
    [InlineData("2030-03-01", 400)]
    [InlineData("2030-03-02", 201)]
    [InlineData("2030-03-15", 201)]
    [InlineData("2030-03-16", 400)]
    [InlineData("2030-02-30", 400)]
    [InlineData("tomorrow", 400)]
    public async Task The_due_date_is_one_to_fourteen_days_from_today(string due, int status)
    {
        var response = await PostAsync(Body(due));

        if (status == 201)
        {
            Assert.Equal(201, (int)response.StatusCode);
        }
        else
        {
            await CreateMemberTests.AssertValidationKeysAsync(response, ["dueDate"]);
        }
    }

    [Fact]
    public async Task Unknown_or_mistyped_ids_are_validation_errors()
    {
        var unknown = await PostAsync(Body(toolId: "0123456789abcdef0123456789abcdef", memberId: "nope"));
        var mistyped = await PostAsync($$"""{"toolId":5,"memberId":["x"],"dueDate":"2030-03-04"}""");

        await CreateMemberTests.AssertValidationKeysAsync(unknown, ["toolId", "memberId"]);
        await CreateMemberTests.AssertValidationKeysAsync(mistyped, ["toolId", "memberId"]);
    }

    [Fact]
    public async Task A_retired_tool_is_unavailable()
    {
        var tool = await app.CreateToolAsync();
        await PatchToolTests.RetireAsync(app, tool);

        var response = await PostAsync(Body(toolId: tool.Id));

        await response.ShouldBeProblemAsync(409, "tool-unavailable");
    }

    [Fact]
    public async Task A_broken_tool_is_unavailable_even_for_a_suspended_member()
    {
        await app.Admin().PatchJsonAsync($"/tools/{_tool.Id}", """{"condition":"broken"}""", _tool.ETag);
        await app.SetStatusAsync(_member.Id, "suspended");

        var response = await PostAsync(Body());

        await response.ShouldBeProblemAsync(409, "tool-unavailable");
    }

    [Fact]
    public async Task A_tool_on_loan_is_unavailable_rather_than_conflicting()
    {
        var other = await app.CreateMemberAsync();
        await app.WalkInAsync(_staff, _tool.Id, other.Id, "2030-03-03");

        var response = await PostAsync(Body());

        await response.ShouldBeProblemAsync(409, "tool-unavailable");
    }

    [Fact]
    public async Task A_suspended_member_cannot_borrow()
    {
        await app.SetStatusAsync(_member.Id, "suspended");

        var response = await PostAsync(Body());

        await response.ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task A_member_over_the_balance_limit_cannot_borrow()
    {
        var expensive = await app.CreateToolAsync(dailyFeeCents: 400);
        await app.WalkInAsync(_staff, expensive.Id, _member.Id, "2030-03-15"); // 14 × 400 = 5600

        var response = await PostAsync(Body());

        await response.ShouldBeProblemAsync(409, "balance-limit-exceeded");
    }

    [Fact]
    public async Task Reservations_and_loans_count_together_toward_the_active_limit()
    {
        foreach (var start in new[] { "2030-03-10", "2030-03-20" })
        {
            await app.ReserveAsync(_member, (await app.CreateToolAsync(dailyFeeCents: 0)).Id, start, $"2030-03-{int.Parse(start[8..]) + 1}");
        }
        await app.WalkInAsync(_staff, (await app.CreateToolAsync(dailyFeeCents: 0)).Id, _member.Id, "2030-03-02");

        var response = await PostAsync(Body());

        await response.ShouldBeProblemAsync(409, "active-limit-exceeded");
    }

    [Fact]
    public async Task Loans_count_toward_the_active_limit_for_reservations()
    {
        for (var i = 0; i < 3; i++)
        {
            await app.WalkInAsync(_staff, (await app.CreateToolAsync(dailyFeeCents: 0)).Id, _member.Id, "2030-03-02");
        }

        var response = await app.As(_member).PostAsJsonAsync("/reservations",
            new { toolId = _tool.Id, startDate = "2030-03-10", endDate = "2030-03-11" });

        await response.ShouldBeProblemAsync(409, "active-limit-exceeded");
    }

    [Theory]
    [InlineData("2030-03-03", "2030-03-05", 409)]
    [InlineData("2030-03-04", "2030-03-06", 201)]
    public async Task A_reservation_inside_the_loan_period_conflicts(string start, string end, int status)
    {
        var other = await app.CreateMemberAsync();
        await app.ReserveAsync(other, _tool.Id, start, end);

        var response = await PostAsync(Body("2030-03-04"));

        if (status == 201)
        {
            Assert.Equal(201, (int)response.StatusCode);
        }
        else
        {
            await response.ShouldBeProblemAsync(409, "reservation-conflict");
        }
    }

    [Fact]
    public async Task A_walk_in_overlapping_the_members_own_reservation_conflicts()
    {
        // LOAN-1 (v0.9 C-8): the member's own reserved reservation blocks a walk-in; it is checked out with the reservation form.
        await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");

        var response = await app.As(_staff).PostAsJsonAsync("/loans", new { toolId = _tool.Id, memberId = _member.Id, dueDate = "2030-03-03" });

        await response.ShouldBeProblemAsync(409, "reservation-conflict");
    }
}
