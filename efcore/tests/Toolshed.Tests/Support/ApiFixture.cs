using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Support;

/// <summary>
/// Runs the API in-process against a scratch database leased for this test run (see <see cref="ScratchDatabase"/>).
/// Shared by every test class through the "Api" collection, so tests run serially.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "xUnit disposes the fixture through IAsyncLifetime.DisposeAsync.")]
public sealed class ApiFixture : IAsyncLifetime
{
    public const string AdminKey = "test-admin-key-0001";

    private ScratchDatabase? _database;
    private ToolshedFactory? _factory;

    public string ScratchDatabaseUrl { get; private set; } = "";

    /// <summary>The running server's services (for example its endpoints).</summary>
    public IServiceProvider Services => _factory!.Services;
    public Api Api { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var devUrl = Environment.GetEnvironmentVariable("DATABASE_URL")
                     ?? throw new InvalidOperationException("DATABASE_URL must point at the development database.");
        _database = await ScratchDatabase.LeaseAsync(devUrl);
        ScratchDatabaseUrl = _database.Url;
        StartFactory(AdminKey);
    }

    /// <summary>Stops the server and starts a new one against the same database.</summary>
    public Task RestartAsync(string? adminKey = null)
    {
        _factory?.Dispose();
        StartFactory(adminKey ?? AdminKey);
        return Task.CompletedTask;
    }

    /// <summary>A separate server on the same database with a different TEST_HOOKS value. Caller disposes it.</summary>
    public WebApplicationFactory<Program> CreateVariant(string testHooks)
    {
        var variant = new ToolshedFactory(ScratchDatabaseUrl, AdminKey, testHooks);
        variant.UseKestrel(0);
        variant.StartServer();
        return variant;
    }

    public async Task DisposeAsync()
    {
        _factory?.Dispose();
        NpgsqlConnection.ClearAllPools();
        if (_database is not null) await _database.DisposeAsync();
    }

    private void StartFactory(string adminKey)
    {
        // Real Kestrel on a free port, not TestServer, so path normalization, body limits and sockets
        // behave as in production.
        _factory = new ToolshedFactory(ScratchDatabaseUrl, adminKey, "1");
        _factory.UseKestrel(0);
        _factory.StartServer();
        Api = new Api(CreateClient(_factory));
    }

    /// <summary>
    /// A plain socket client for the Kestrel server. Header values are sent as UTF-8 bytes, so tests can send
    /// non-ASCII header values the way any raw HTTP client could.
    /// </summary>
    public static HttpClient CreateClient(WebApplicationFactory<Program> factory)
    {
        var address = factory.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>()
            .Addresses.First();
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            RequestHeaderEncodingSelector = (_, _) => System.Text.Encoding.UTF8,
        };
        return new HttpClient(handler) { BaseAddress = new Uri(address) };
    }

    private sealed class ToolshedFactory(string databaseUrl, string adminKey, string testHooks)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("DATABASE_URL", databaseUrl);
            builder.UseSetting("ADMIN_API_KEY", adminKey);
            builder.UseSetting("TEST_HOOKS", testHooks);
            builder.ConfigureServices(services => services.AddSingleton<IInterceptor>(SaveFaults.Instance));
        }
    }
}

[CollectionDefinition("Api")]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>;

/// <summary>Base class for HTTP tests: resets the server to a known clock before each test.</summary>
[Collection("Api")]
public abstract class ApiTest(ApiFixture fixture) : IAsyncLifetime
{
    protected ApiFixture Fixture { get; } = fixture;
    protected Api Api => Fixture.Api;

    public virtual Task InitializeAsync()
    {
        SaveFaults.Instance.Disarm(); // a test that failed before its armed save must not affect this one
        return Api.ResetAsync();
    }
    public virtual Task DisposeAsync() => Task.CompletedTask;
}
