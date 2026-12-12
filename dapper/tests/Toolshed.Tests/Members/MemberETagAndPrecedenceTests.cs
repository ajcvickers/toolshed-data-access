using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

/// <summary>ETAG-1 for members, MEM-2 lengths, and GEN-8 ordering on PATCH /members and POST /members/{id}/api-key.</summary>
public class MemberETagAndPrecedenceTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Theory]
    [InlineData("""{"role":"staff"}""")]
    [InlineData("""{"status":"suspended"}""")]
    [InlineData("""{"displayName":"Renamed"}""")]
    public async Task Changing_one_property_changes_the_member_etag(string json)
    {
        var member = await app.CreateMemberAsync();

        var response = await app.Admin().PatchJsonAsync($"/members/{member.Id}", json, member.ETag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.NotEqual(member.ETag, response.Headers.ETag!.Tag);
        Assert.Equal(response.Headers.ETag!.Tag, await app.ETagOfAsync(member.Id));
    }

    [Fact]
    public async Task A_balance_change_keeps_the_member_etag()
    {
        var staff = await app.CreateMemberAsync("staff");
        var member = await app.CreateMemberAsync();

        var paid = await app.As(staff).PostAsJsonAsync($"/members/{member.Id}/payments", new { amountCents = 100 });

        Assert.Equal(201, (int)paid.StatusCode);
        Assert.Equal(-100, await app.BalanceOfAsync(member.Id));
        Assert.Equal(member.ETag, await app.ETagOfAsync(member.Id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("\"wrong\"")]
    public async Task Suspension_comes_before_preconditions(string? ifMatch)
    {
        var member = await app.CreateMemberAsync();
        await app.SetStatusAsync(member.Id, "suspended");

        var response = await app.As(member).PatchJsonAsync($"/members/{member.Id}", """{"displayName":"X"}""", ifMatch);

        await response.ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task Forbidden_comes_before_suspension_on_patch()
    {
        var staff = await app.CreateMemberAsync("staff");
        var other = await app.CreateMemberAsync();
        await app.SetStatusAsync(staff.Id, "suspended");

        var response = await app.As(staff).PatchJsonAsync($"/members/{other.Id}", """{"displayName":"X"}""", other.ETag);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Forbidden_comes_before_suspension_on_rotate()
    {
        var staff = await app.CreateMemberAsync("staff");
        var other = await app.CreateMemberAsync();
        await app.SetStatusAsync(staff.Id, "suspended");

        var response = await app.As(staff).PostAsync($"/members/{other.Id}/api-key", null);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Staff_naming_an_unknown_member_on_rotate_get_404_not_403()
    {
        var staff = await app.CreateMemberAsync("staff");

        var response = await app.As(staff).PostAsync("/members/no-such-member/api-key", null);

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task Email_length_counts_code_points()
    {
        // Each emoji is one code point but two UTF-16 units; 248 of them plus "@x.org" is exactly 254 code points.
        var local = string.Concat(Enumerable.Repeat("😀", 248));
        var create = (string email) => app.Admin().PostAsJsonAsync("/members", new { email, displayName = "Long", role = "member" });

        Assert.Equal(201, (int)(await create(local + "@x.org")).StatusCode);
        var tooLong = await create("😀" + local + "@x.org"); // 255 code points
        var problem = await tooLong.ShouldBeProblemAsync(400, "validation");
        Assert.True(problem.GetProperty("errors").TryGetProperty("email", out _));
    }
}
