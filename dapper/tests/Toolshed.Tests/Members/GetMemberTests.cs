using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class GetMemberTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task A_member_gets_themselves_by_id()
    {
        var member = await app.CreateMemberAsync();

        var response = await app.As(member).GetAsync($"/members/{member.Id}");

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(member.ETag, response.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task A_member_naming_another_member_gets_404()
    {
        var member = await app.CreateMemberAsync();
        var other = await app.CreateMemberAsync();

        var response = await app.As(member).GetAsync($"/members/{other.Id}");

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task Staff_get_any_member()
    {
        var staff = await app.CreateMemberAsync("staff");
        var other = await app.CreateMemberAsync();

        var response = await app.As(staff).GetAsync($"/members/{other.Id}");

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(other.Id, (await response.ReadJsonAsync()).GetProperty("id").GetString());
    }
}
