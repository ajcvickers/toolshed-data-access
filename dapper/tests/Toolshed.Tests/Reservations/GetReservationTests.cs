using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

public class GetReservationTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    public Task InitializeAsync() => app.StartAtAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task The_owner_and_staff_get_a_reservation()
    {
        var member = await app.CreateMemberAsync();
        var tool = await app.CreateToolAsync();
        var id = await app.ReserveAsync(member, tool.Id, "2030-03-05", "2030-03-06");
        var staff = await app.CreateMemberAsync("staff");

        foreach (var client in new[] { app.As(member), app.As(staff) })
        {
            var response = await client.GetAsync($"/reservations/{id}");
            Assert.Equal(200, (int)response.StatusCode);
            var body = await response.ReadJsonAsync();
            Assert.Equal(id, body.GetProperty("id").GetString());
            Assert.Equal("2030-03-05", body.GetProperty("startDate").GetString());
        }
    }

    [Fact]
    public async Task Another_member_gets_404()
    {
        var member = await app.CreateMemberAsync();
        var other = await app.CreateMemberAsync();
        var id = await app.ReserveAsync(member, (await app.CreateToolAsync()).Id, "2030-03-05", "2030-03-06");

        await (await app.As(other).GetAsync($"/reservations/{id}")).ShouldBeProblemAsync(404, "not-found");
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("a.b~c_d-e")]
    [InlineData("%C3%A9")]
    public async Task Unknown_reservations_give_404(string id)
    {
        await (await app.Admin().GetAsync($"/reservations/{id}")).ShouldBeProblemAsync(404, "not-found");
    }
}
