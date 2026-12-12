using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

/// <summary>RES-7. Today is 2030-03-01.</summary>
public class CancelReservationTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _member = null!;
    private TestTool _tool = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _member = await app.CreateMemberAsync();
        _tool = await app.CreateToolAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> CancelAsync(string id, HttpClient? client = null, HttpContent? body = null) =>
        (client ?? app.As(_member)).PostAsync($"/reservations/{id}/cancel", body);

    [Fact]
    public async Task The_owner_cancels_before_the_start_date()
    {
        var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");

        var response = await CancelAsync(id);

        Assert.Equal(200, (int)response.StatusCode);
        var body = await response.ReadJsonAsync();
        Assert.Equal(id, body.GetProperty("id").GetString());
        Assert.Equal("cancelled", body.GetProperty("status").GetString());
        Assert.Equal("cancelled", (await (await app.As(_member).GetAsync($"/reservations/{id}")).ReadJsonAsync()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_owner_cannot_cancel_on_the_start_date()
    {
        var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-01", "2030-03-04");

        await (await CancelAsync(id)).ShouldBeProblemAsync(409, "invalid-state");
    }

    [Theory]
    [InlineData("staff")]
    [InlineData("admin")]
    public async Task Staff_cancel_on_the_start_date(string role)
    {
        var staff = await app.CreateMemberAsync(role);
        var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-01", "2030-03-04");

        Assert.Equal(200, (int)(await CancelAsync(id, app.As(staff))).StatusCode);
    }

    [Fact]
    public async Task Staff_cancelling_their_own_reservation_on_the_start_date_succeeds()
    {
        var staff = await app.CreateMemberAsync("staff");
        var id = await app.ReserveAsync(staff, _tool.Id, "2030-03-01", "2030-03-04");

        Assert.Equal(200, (int)(await CancelAsync(id, app.As(staff))).StatusCode);
    }

    [Fact]
    public async Task Cancelling_twice_is_an_invalid_state()
    {
        var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");
        await CancelAsync(id);

        await (await CancelAsync(id)).ShouldBeProblemAsync(409, "invalid-state");
        await (await CancelAsync(id, app.Admin())).ShouldBeProblemAsync(409, "invalid-state");
    }

    [Fact]
    public async Task An_expired_reservation_cannot_be_cancelled()
    {
        var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-01", "2030-03-04");
        await app.SetClockAsync(new DateTime(2030, 3, 2, 0, 0, 0, DateTimeKind.Utc));

        await (await CancelAsync(id, app.Admin())).ShouldBeProblemAsync(409, "invalid-state");
    }

    [Fact]
    public async Task Another_member_gets_404_and_unknown_ids_404()
    {
        var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");
        var other = await app.CreateMemberAsync();

        await (await CancelAsync(id, app.As(other))).ShouldBeProblemAsync(404, "not-found");
        await (await CancelAsync("nope")).ShouldBeProblemAsync(404, "not-found");
        await (await CancelAsync(new string('z', 1990))).ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task A_suspended_member_gets_404_before_suspension()
    {
        var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");
        var other = await app.CreateMemberAsync();
        await app.SetStatusAsync(other.Id, "suspended");

        await (await CancelAsync(id, app.As(other))).ShouldBeProblemAsync(404, "not-found");
        await (await CancelAsync("nope", app.As(other))).ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task A_suspended_owner_cannot_cancel()
    {
        var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");
        await app.SetStatusAsync(_member.Id, "suspended");

        await (await CancelAsync(id)).ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task Any_body_is_ignored()
    {
        var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");

        var response = await CancelAsync(id, body: new StringContent("not json", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task Cancelling_frees_the_tool_and_the_active_slot()
    {
        var ids = new List<string>();
        for (var i = 0; i < 3; i++) ids.Add(await app.ReserveAsync(_member, (await app.CreateToolAsync()).Id, "2030-03-02", "2030-03-04"));
        var held = await app.ReserveAsync(await app.CreateMemberAsync(), _tool.Id, "2030-03-02", "2030-03-04");

        await CancelAsync(ids[0]);
        await CancelAsync(held, app.Admin());

        await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");
    }

    [Fact]
    public async Task Parallel_cancels_have_one_winner()
    {
        // The race window is small, so run several rounds; one round alone missed a removed lock most of the time.
        var client = app.As(_member);
        for (var round = 0; round < 20; round++)
        {
            var id = await app.ReserveAsync(_member, _tool.Id, "2030-03-02", "2030-03-04");

            var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => client.PostAsync($"/reservations/{id}/cancel", null)));

            Assert.Single(responses, r => (int)r.StatusCode == 200);
            foreach (var response in responses.Where(r => (int)r.StatusCode != 200))
            {
                await response.ShouldBeProblemAsync(409, "invalid-state");
            }
        }
    }
}
