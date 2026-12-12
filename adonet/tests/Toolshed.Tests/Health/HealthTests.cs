using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Health;

public class HealthTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task OPS1_health_is_200_json_without_auth()
    {
        var response = await Api.GetAsync("/health");

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task AUTH1_health_ignores_authorization_header()
    {
        var response = await Api.GetAsync("/health", apiKey: "not-a-key");

        Assert.Equal(200, (int)response.StatusCode);
    }
}
