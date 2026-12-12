using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

/// <summary>GEN-17 races for loans: LOAN-1 (with RES-7) and LOAN-4. Today is 2030-03-01.</summary>
public class LoanConcurrencyTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Concurrent_checkouts_of_one_reservation_have_one_winner()
    {
        var member = await app.CreateMemberAsync();
        var tool = await app.CreateToolAsync(dailyFeeCents: 300);
        var reservationId = await app.ReserveAsync(member, tool.Id, "2030-03-01", "2030-03-04");
        var client = app.As(_staff);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => client.PostAsJsonAsync("/loans", new { reservationId })));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            await response.ShouldBeProblemAsync(409, "invalid-state");
        }
        Assert.Equal(900, await app.BalanceOfAsync(member.Id));
    }

    [Fact]
    public async Task A_cancel_racing_a_checkout_has_one_winner()
    {
        var client = app.As(_staff);
        for (var round = 0; round < 5; round++)
        {
            var member = await app.CreateMemberAsync();
            var tool = await app.CreateToolAsync();
            var reservationId = await app.ReserveAsync(member, tool.Id, "2030-03-01", "2030-03-02");

            var responses = await Task.WhenAll(
                client.PostAsJsonAsync("/loans", new { reservationId }),
                client.PostAsync($"/reservations/{reservationId}/cancel", null));

            Assert.Single(responses, r => (int)r.StatusCode is 200 or 201);
            await responses.Single(r => (int)r.StatusCode is not (200 or 201)).ShouldBeProblemAsync(409, "invalid-state");
        }
    }

    [Fact]
    public async Task Walk_ins_of_one_tool_have_one_winner()
    {
        var tool = await app.CreateToolAsync();
        var members = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => app.CreateMemberAsync()));
        var client = app.As(_staff);

        var responses = await Task.WhenAll(members.Select(m =>
            client.PostAsJsonAsync("/loans", new { toolId = tool.Id, memberId = m.Id, dueDate = "2030-03-04" })));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            Assert.Equal(409, (int)response.StatusCode);
            var type = (await response.ReadJsonAsync()).GetProperty("type").GetString();
            Assert.Contains(type, new[] { "tool-unavailable", "reservation-conflict" }.Select(t => $"https://toolshed.example/problems/{t}"));
        }
    }

    [Fact]
    public async Task One_member_borrowing_many_tools_at_once_gets_three()
    {
        var member = await app.CreateMemberAsync();
        var tools = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => app.CreateToolAsync(dailyFeeCents: 0)));
        var client = app.As(_staff);

        var responses = await Task.WhenAll(tools.Select(t =>
            client.PostAsJsonAsync("/loans", new { toolId = t.Id, memberId = member.Id, dueDate = "2030-03-04" })));

        Assert.Equal(3, responses.Count(r => (int)r.StatusCode == 201));
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            await response.ShouldBeProblemAsync(409, "active-limit-exceeded");
        }
    }

    [Fact]
    public async Task Walk_ins_and_reservations_by_one_member_share_the_limit()
    {
        var member = await app.CreateMemberAsync();
        var tools = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => app.CreateToolAsync(dailyFeeCents: 0)));
        var staff = app.As(_staff);
        var own = app.As(member);

        var responses = await Task.WhenAll(tools.Select((t, i) => i % 2 == 0
            ? staff.PostAsJsonAsync("/loans", new { toolId = t.Id, memberId = member.Id, dueDate = "2030-03-04" })
            : own.PostAsJsonAsync("/reservations", new { toolId = t.Id, startDate = "2030-03-10", endDate = "2030-03-12" })));

        Assert.Equal(3, responses.Count(r => (int)r.StatusCode == 201));
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            await response.ShouldBeProblemAsync(409, "active-limit-exceeded");
        }
    }

    [Fact]
    public async Task Concurrent_returns_of_one_loan_have_one_winner()
    {
        var member = await app.CreateMemberAsync();
        var tool = await app.CreateToolAsync(dailyFeeCents: 100);
        var loanId = await app.WalkInAsync(_staff, tool.Id, member.Id, "2030-03-02");
        await app.SetClockAsync(new DateTime(2030, 3, 4, 9, 0, 0, DateTimeKind.Utc));
        var client = app.As(_staff);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => client.PostAsJsonAsync($"/loans/{loanId}/return", new { condition = "good" })));

        Assert.Single(responses, r => (int)r.StatusCode == 200);
        foreach (var response in responses.Where(r => (int)r.StatusCode != 200))
        {
            await response.ShouldBeProblemAsync(409, "invalid-state");
        }
        Assert.Equal(100 + 2 * 100 * 2, await app.BalanceOfAsync(member.Id));
    }
}
