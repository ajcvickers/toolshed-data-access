using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class AuthTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Theory]
    [InlineData(null)]
    [InlineData("Bearer")]
    [InlineData("Bearer ")]
    [InlineData("Bearer wrong")]
    [InlineData("Basic Adm!n-key~42")]
    [InlineData("BearerAdm!n-key~42")]
    [InlineData("Adm!n-key~42")]
    public async Task AUTH1_missing_malformed_or_unknown_key_is_401(string? header)
    {
        var headers = header is null ? null : new Dictionary<string, string> { ["Authorization"] = header };

        var response = await Api.GetAsync("/members/me", headers: headers);

        await Problem.AssertAsync(response, 401, "unauthenticated");
    }

    [Theory]
    [InlineData("bEaReR")]
    [InlineData("BEARER")]
    [InlineData("bearer")]
    public async Task AUTH1_scheme_is_case_insensitive(string scheme)
    {
        var response = await Api.GetAsync("/members/me",
            headers: new Dictionary<string, string> { ["Authorization"] = $"{scheme} {ApiClient.AdminKey}" });

        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task AUTH1_a_key_differing_only_in_letter_case_is_unknown()
    {
        // v0.10 C-16: keys are compared exactly.
        var (_, key) = await Api.CreateMemberAsync();
        var swapped = new string(key.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)).ToArray());
        Assert.NotEqual(key, swapped);

        foreach (var variant in new[] { swapped, key.ToUpperInvariant(), key.ToLowerInvariant(), ApiClient.AdminKey.ToUpperInvariant() }
                     .Where(v => v != key))
            await Problem.AssertAsync(await Api.GetAsync("/members/me", variant), 401, "unauthenticated");
        Assert.Equal(200, (int)(await Api.GetAsync("/members/me", key)).StatusCode);
    }

    [Fact]
    public async Task AUTH1_unauthenticated_beats_unknown_resource()
    {
        var response = await Api.GetAsync("/members/does-not-exist");

        await Problem.AssertAsync(response, 401, "unauthenticated");
    }
}
