using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Foundations;

public class HealthTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task Health_returns_200_with_json_and_needs_no_auth()
    {
        var anonymous = await app.Anonymous().GetAsync("/health");
        var withBadKey = await app.WithKey("nonsense").GetAsync("/health");

        foreach (var response in new[] { anonymous, withBadKey })
        {
            Assert.Equal(200, (int)response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        }
    }
}
