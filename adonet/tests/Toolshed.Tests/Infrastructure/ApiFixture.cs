using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Toolshed.Tests.Infrastructure;

/// <summary>
/// One in-process server over one scratch database, shared by the tests of a class.
/// </summary>
public class ApiFixture : IAsyncLifetime
{
    public const string AdminKey = "Adm!n-key~42";

    private readonly Dictionary<string, string?> _settings = new();
    private ToolshedFactory? _factory;

    private TestDatabase? _database;

    public TestDatabase Database => _database ?? throw new InvalidOperationException("Fixture not initialized.");

    /// <summary>What the server has logged so far, including the unexpected exceptions behind 500 responses.</summary>
    public ServerLog ServerLog { get; } = new();

    public IServiceProvider Services => Factory.Services;

    private ToolshedFactory Factory => _factory ?? throw new InvalidOperationException("Fixture not initialized.");

    /// <summary>Overrides a server setting; takes effect on the next start.</summary>
    public void Set(string key, string? value) => _settings[key] = value;

    public virtual async ValueTask InitializeAsync()
    {
        _database = await TestDatabasePool.LeaseAsync();
        _settings["DATABASE_URL"] = Database.Url;
        _settings["ADMIN_API_KEY"] = AdminKey;
        _settings.TryAdd("TEST_HOOKS", "1");
        _settings["DB_MAX_POOL_SIZE"] = "20";
        Start();
    }

    public HttpClient CreateClient() => Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
    });

    /// <summary>Stops the server and starts a new one over the same database.</summary>
    public async Task RestartAsync()
    {
        await Factory.DisposeAsync();
        Start();
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null) await _factory.DisposeAsync();
        if (_database is not null) TestDatabasePool.Return(_database);
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs a query directly against the test database (for assertions on stored state).</summary>
    public async Task<object?> ScalarAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = new Npgsql.NpgsqlConnection(Database.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync();
    }

    public async Task ExecAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = new Npgsql.NpgsqlConnection(Database.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }

    private void Start()
    {
        _factory = new ToolshedFactory(new Dictionary<string, string?>(_settings), ServerLog);
        _ = _factory.Server; // starts the host, which migrates and seeds
    }

    private sealed class ToolshedFactory(IReadOnlyDictionary<string, string?> settings, ServerLog log)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings))
            .ConfigureLogging(logging => logging.AddProvider(log));
    }
}
