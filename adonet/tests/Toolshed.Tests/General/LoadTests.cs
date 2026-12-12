using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.General;

public class LoadTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task RUN7_64_concurrent_requests_all_succeed()
    {
        await Api.CreateToolAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Api.GetAsync("/tools?q=dr", ApiClient.AdminKey)));

        Assert.All(responses, r => Assert.Equal(200, (int)r.StatusCode));
    }
}
