namespace Toolshed.Tests.Infrastructure;

/// <summary>
/// Base for HTTP-level tests: one server and database per test class, reset before every test.
/// </summary>
public abstract class ApiTestBase : IClassFixture<ApiFixture>, IAsyncLifetime
{
    protected ApiTestBase(ApiFixture fixture)
    {
        Fixture = fixture;
        Api = new ApiClient(fixture.CreateClient);
    }

    protected ApiFixture Fixture { get; }

    protected ApiClient Api { get; }

    public virtual async ValueTask InitializeAsync() => await Api.ResetAsync();

    public virtual ValueTask DisposeAsync()
    {
        // Surface server-side exceptions in the test output.
        foreach (var entry in Fixture.ServerLog.Errors) TestContext.Current.TestOutputHelper?.WriteLine(entry.ToString());
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    /// <summary>Sets the server clock, then resets, so that the test's data starts at that moment (OPS-3).</summary>
    protected async Task StartAtAsync(string isoTimestamp)
    {
        await Api.SetClockAsync(DateTimeOffset.Parse(isoTimestamp, System.Globalization.CultureInfo.InvariantCulture));
        await Api.ResetAsync();
    }
}
