using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Foundations;

public class MemberMeTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task Me_returns_the_built_in_admin_with_an_etag()
    {
        var response = await app.Admin().GetAsync("/members/me");

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var etag = response.Headers.ETag;
        Assert.NotNull(etag);
        Assert.False(etag.IsWeak);
        Assert.StartsWith("\"", etag.Tag);

        var member = await response.ReadJsonAsync();
        Assert.Equal(JsonValueKind.String, member.GetProperty("id").ValueKind);
        Assert.Equal("admin@toolshed.local", member.GetProperty("email").GetString());
        Assert.Equal("Administrator", member.GetProperty("displayName").GetString());
        Assert.Equal("admin", member.GetProperty("role").GetString());
        Assert.Equal("active", member.GetProperty("status").GetString());
        Assert.Equal(0, member.GetProperty("balanceCents").GetInt64());
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", member.GetProperty("createdAt").GetString());
        Assert.False(member.TryGetProperty("apiKey", out _));
    }

    [Fact]
    public async Task Get_by_id_matches_me()
    {
        var me = await app.Admin().GetAsync("/members/me");
        var id = (await me.ReadJsonAsync()).GetProperty("id").GetString();

        var byId = await app.Admin().GetAsync($"/members/{id}");

        Assert.Equal(200, (int)byId.StatusCode);
        Assert.Equal(me.Headers.ETag, byId.Headers.ETag);
        Assert.Equal(await me.Content.ReadAsStringAsync(), await byId.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task If_none_match_with_the_current_etag_gives_304_with_the_etag_and_no_body()
    {
        var etag = (await app.Admin().GetAsync("/members/me")).Headers.ETag!.Tag;

        var response = await GetWithIfNoneMatchAsync(" " + etag + " ");

        Assert.Equal(304, (int)response.StatusCode);
        Assert.Equal(etag, response.Headers.ETag?.Tag);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("*")]
    [InlineData("W/{etag}")]
    [InlineData("{etag}, \"x\"")]
    [InlineData("\"different\"")]
    public async Task Any_other_if_none_match_gives_200(string template)
    {
        var etag = (await app.Admin().GetAsync("/members/me")).Headers.ETag!.Tag;

        var response = await GetWithIfNoneMatchAsync(template.Replace("{etag}", etag));

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("does-not-exist")]
    [InlineData("a.b~c_d-e")]
    [InlineData("%C3%A9")]
    [InlineData("0")]
    public async Task Unknown_member_id_gives_404(string id)
    {
        var response = await app.Admin().GetAsync($"/members/{id}");

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task Very_long_member_id_gives_404()
    {
        var response = await app.Admin().GetAsync("/members/" + new string('a', 1990));

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    private async Task<HttpResponseMessage> GetWithIfNoneMatchAsync(string value)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/members/me");
        request.Headers.TryAddWithoutValidation("If-None-Match", value);
        return await app.Admin().SendAsync(request);
    }
}
