using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Toolshed.Tests.Infrastructure;

/// <summary>
/// The real Toolshed server, hosted in-process against its own scratch database.
/// Test classes share one instance through <c>IClassFixture&lt;ToolshedApp&gt;</c>, so classes can run in parallel.
/// </summary>
public class ToolshedApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminKey = "test-admin-key";

    private ScratchDatabase? _database;

    /// <summary>The scratch database. Created in <see cref="InitializeAsync"/>.</summary>
    public ScratchDatabase Database => _database ?? throw new InvalidOperationException("Not initialized.");

    /// <summary>The value given to the server as TEST_HOOKS.</summary>
    protected virtual string TestHooks => "1";

    public virtual async Task InitializeAsync() => _database = await ScratchDatabase.CreateAsync();

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        if (_database is not null) await _database.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("DATABASE_URL", Database.Url);
        builder.UseSetting("ADMIN_API_KEY", AdminKey);
        builder.UseSetting("TEST_HOOKS", TestHooks);
    }

    public HttpClient Anonymous() => CreateClient();

    public HttpClient WithKey(string apiKey)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return client;
    }

    public HttpClient Admin() => WithKey(AdminKey);

    public async Task SetClockAsync(DateTime utc)
    {
        var response = await Anonymous().PutAsJsonAsync("/_test/clock", new { now = utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") });
        Assert.Equal(204, (int)response.StatusCode);
    }

    public async Task ClearClockAsync()
    {
        var response = await Anonymous().DeleteAsync("/_test/clock");
        Assert.Equal(204, (int)response.StatusCode);
    }

    public async Task ResetAsync()
    {
        var response = await Anonymous().PostAsync("/_test/reset", null);
        Assert.Equal(204, (int)response.StatusCode);
    }
}

/// <summary>A server started with TEST_HOOKS=0.</summary>
public sealed class ToolshedAppWithoutHooks : ToolshedApp
{
    protected override string TestHooks => "0";
}
