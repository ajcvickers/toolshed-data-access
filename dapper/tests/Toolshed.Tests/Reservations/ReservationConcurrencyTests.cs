using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

/// <summary>GEN-17 races for reservations: RES-4 (and RES-7 in Task 20).</summary>
public class ReservationConcurrencyTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    public Task InitializeAsync() => app.StartAtAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Overlapping_reservations_for_one_tool_have_one_winner()
    {
        var tool = await app.CreateToolAsync();
        var members = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => app.CreateMemberAsync()));

        var responses = await Task.WhenAll(members.Select((m, i) => app.As(m).PostAsJsonAsync("/reservations",
            new { toolId = tool.Id, startDate = $"2030-03-{10 + i % 3:D2}", endDate = "2030-03-14" })));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            await response.ShouldBeProblemAsync(409, "reservation-conflict");
        }
    }

    [Fact]
    public async Task One_member_reserving_many_tools_at_once_gets_three()
    {
        var member = await app.CreateMemberAsync();
        var tools = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => app.CreateToolAsync()));
        var client = app.As(member);

        var responses = await Task.WhenAll(tools.Select(t => client.PostAsJsonAsync("/reservations",
            new { toolId = t.Id, startDate = "2030-03-10", endDate = "2030-03-12" })));

        Assert.Equal(3, responses.Count(r => (int)r.StatusCode == 201));
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            await response.ShouldBeProblemAsync(409, "active-limit-exceeded");
        }
    }
}
