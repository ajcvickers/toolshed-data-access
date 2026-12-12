using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Health;

public class UnknownRouteTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task GEN14_unknown_route_is_404_not_found() =>
        await Problem.AssertAsync(await Api.GetAsync("/nope", ApiClient.AdminKey), 404, "not-found");
}

public class UnknownDottedRouteTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Theory]
    [InlineData("/nope.json")]
    [InlineData("/tools/abc/x.y")]
    [InlineData("/members/me/avatar.png")]
    public async Task GEN14_unknown_route_that_looks_like_a_file_is_a_not_found_problem(string path)
    {
        await Problem.AssertAsync(await Api.GetAsync(path, ApiClient.AdminKey), 404, "not-found");
        Assert.Contains((int)(await Api.GetAsync(path)).StatusCode, new[] { 401, 404 });
    }
}
