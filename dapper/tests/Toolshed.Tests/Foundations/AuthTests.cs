using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Foundations;

public class AuthTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Theory]
    [InlineData(null)]
    [InlineData("Bearer")]
    [InlineData("Bearer ")]
    [InlineData("Basic test-admin-key")]
    [InlineData("Bearer wrong")]
    [InlineData("Bearer test-admin-key-and-more")]
    [InlineData("test-admin-key")]
    [InlineData("Bearer TEST-ADMIN-KEY")]
    [InlineData("Bearer Test-admin-key")]
    public async Task Missing_malformed_or_unknown_key_gives_401(string? authorization)
    {
        var response = await SendAsync("/members/me", authorization);

        await response.ShouldBeProblemAsync(401, "unauthenticated");
    }

    [Theory]
    [InlineData("Bearer test-admin-key")]
    [InlineData("bearer test-admin-key")]
    [InlineData("BEARER test-admin-key")]
    public async Task Scheme_name_is_case_insensitive(string authorization)
    {
        var response = await SendAsync("/members/me", authorization);

        Assert.Equal(200, (int)response.StatusCode);
    }

    /// <summary>AUTH-1 (stage-1 v0.10, C-16): keys are compared exactly, so an issued key in another letter case is unknown.</summary>
    [Fact]
    public async Task An_issued_key_in_another_letter_case_is_unknown()
    {
        var member = await app.CreateMemberAsync();
        var swapped = new string(member.ApiKey.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)).ToArray());
        Assert.NotEqual(member.ApiKey, swapped);

        Assert.Equal(200, (int)(await SendAsync("/members/me", $"Bearer {member.ApiKey}")).StatusCode);
        await (await SendAsync("/members/me", $"Bearer {swapped}")).ShouldBeProblemAsync(401, "unauthenticated");
        await (await SendAsync("/members/me", $"Bearer {member.ApiKey.ToUpperInvariant()}")).ShouldBeProblemAsync(401, "unauthenticated");
    }

    [Fact]
    public async Task Test_hooks_need_no_authentication_and_ignore_the_header()
    {
        var response = await SendAsync("/_test/reset", "Bearer wrong", HttpMethod.Post);

        Assert.Equal(204, (int)response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(string path, string? authorization, HttpMethod? method = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }
        return await app.Anonymous().SendAsync(request);
    }
}
