using Microsoft.Extensions.Logging;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Ops;

public class LoggingTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task Each_request_is_logged_once_without_its_query_string()
    {
        await Api.GetAsync("/members?q=private-search-term", ApiClient.AdminKey);

        var line = Assert.Single(Fixture.ServerLog.Entries,
            e => e.Category.EndsWith(".RequestLogging", StringComparison.Ordinal) && e.Message.StartsWith("GET /members ", StringComparison.Ordinal));
        Assert.Contains(" 200 ", line.Message);
        Assert.DoesNotContain(Fixture.ServerLog.Entries, e => e.Message.Contains("private-search-term", StringComparison.Ordinal));
    }

    [Fact]
    public void Startup_warns_that_test_hooks_are_enabled() =>
        Assert.Contains(Fixture.ServerLog.Entries,
            e => e.Level == LogLevel.Warning && e.Message.Contains("TEST_HOOKS", StringComparison.Ordinal));
}
