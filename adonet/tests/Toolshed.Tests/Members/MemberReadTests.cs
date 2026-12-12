using System.Text.RegularExpressions;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public partial class MemberReadTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task AUTH2_builtin_admin_member_shape()
    {
        var response = await Api.GetAsync("/members/me", ApiClient.AdminKey);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        var me = await ApiClient.JsonAsync(response);
        Assert.False(string.IsNullOrEmpty(me.GetProperty("id").GetString()));
        Assert.Equal("admin@toolshed.local", me.GetProperty("email").GetString());
        Assert.Equal("Administrator", me.GetProperty("displayName").GetString());
        Assert.Equal("admin", me.GetProperty("role").GetString());
        Assert.Equal("active", me.GetProperty("status").GetString());
        Assert.Equal(0, me.GetProperty("balanceCents").GetInt64());
        Assert.Matches(TimestampPattern(), me.GetProperty("createdAt").GetString());
        Assert.False(me.TryGetProperty("apiKey", out _));
        Assert.Matches(StrongETagPattern(), response.Headers.ETag!.ToString());
    }

    [Fact]
    public async Task MEM4_me_behaves_like_get_by_own_id()
    {
        var me = await Api.GetAsync("/members/me", ApiClient.AdminKey);
        var id = (await ApiClient.JsonAsync(me)).GetProperty("id").GetString();

        var byId = await Api.GetAsync($"/members/{id}", ApiClient.AdminKey);

        Assert.Equal(200, (int)byId.StatusCode);
        Assert.Equal(await me.Content.ReadAsStringAsync(), await byId.Content.ReadAsStringAsync());
        Assert.Equal(me.Headers.ETag, byId.Headers.ETag);
    }

    [Fact]
    public async Task MEM4_me_supports_if_none_match_304()
    {
        var etag = (await Api.GetAsync("/members/me", ApiClient.AdminKey)).Headers.ETag!.ToString();

        var response = await Api.GetAsync("/members/me", ApiClient.AdminKey,
            new Dictionary<string, string> { ["If-None-Match"] = $"  {etag} " });

        Assert.Equal(304, (int)response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(etag, response.Headers.ETag!.ToString());
    }

    [Theory]
    [InlineData("*")]
    [InlineData("W/{0}")]
    [InlineData("{0}, \"zzz\"")]
    [InlineData("\"999\"")]
    public async Task ETAG3_other_if_none_match_gives_200(string template)
    {
        var etag = (await Api.GetAsync("/members/me", ApiClient.AdminKey)).Headers.ETag!.ToString();

        var response = await Api.GetAsync("/members/me", ApiClient.AdminKey,
            new Dictionary<string, string> { ["If-None-Match"] = string.Format(template, etag) });

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task GEN3_unknown_member_id_is_404()
    {
        var response = await Api.GetAsync("/members/zzz", ApiClient.AdminKey);

        await Problem.AssertAsync(response, 404, "not-found");
    }

    [GeneratedRegex(@"\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ\z")]
    private static partial Regex TimestampPattern();

    [GeneratedRegex("\\A\"[^\"]+\"\\z")]
    private static partial Regex StrongETagPattern();
}
