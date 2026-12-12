using Toolshed.Tests.Support;

namespace Toolshed.Tests;

public class HealthTests(ApiFixture fixture) : ApiTest(fixture)
{

    [Fact]
    public async Task OPS_1_health_is_200_json_without_auth()
    {
        var r = await Api.Get("/health", key: null);
        Assert.Equal(200, r.Status);
        Assert.Equal("application/json", r.MediaType);
    }

    [Fact]
    public async Task GEN_14_unknown_route_is_404_problem()
    {
        var r = await Api.Get("/nope");
        Assert.Equal(404, r.Status);
        Assert.Equal("application/problem+json", r.MediaType);
        Assert.Equal("not-found", r.ProblemType);
        Assert.Equal(404, r.Json.GetProperty("status").GetInt32());
    }
}
