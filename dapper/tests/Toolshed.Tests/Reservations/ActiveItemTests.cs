using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

/// <summary>RES-3 rule 4: what counts as an active item — reserved reservations plus active loans, each item once. Today is 2030-03-01.</summary>
public class ActiveItemTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpResponseMessage> ReserveAsync() =>
        await app.As(_member).PostAsJsonAsync("/reservations",
            new { toolId = (await app.CreateToolAsync()).Id, startDate = "2030-03-10", endDate = "2030-03-11" });

    [Fact]
    public async Task Returned_loans_do_not_count()
    {
        for (var i = 0; i < 3; i++)
        {
            var loanId = await app.WalkInAsync(_staff, (await app.CreateToolAsync()).Id, _member.Id, "2030-03-03");
            Assert.Equal(200, (int)(await app.As(_staff).PostAsJsonAsync($"/loans/{loanId}/return", new { condition = "good" })).StatusCode);
        }

        Assert.Equal(201, (int)(await ReserveAsync()).StatusCode);
    }

    [Fact]
    public async Task A_checked_out_reservation_counts_once_as_its_loan()
    {
        var today = await app.ReserveAsync(_member, (await app.CreateToolAsync()).Id, "2030-03-01", "2030-03-02");
        await app.ReserveAsync(_member, (await app.CreateToolAsync()).Id, "2030-03-05", "2030-03-06");
        await app.CheckOutAsync(_staff, today);

        // One active loan and one reserved reservation: two items, so a third is allowed and a fourth is not.
        Assert.Equal(201, (int)(await ReserveAsync()).StatusCode);
        await (await ReserveAsync()).ShouldBeProblemAsync(409, "active-limit-exceeded");
    }
}
