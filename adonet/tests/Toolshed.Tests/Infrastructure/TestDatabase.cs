using System.Collections.Concurrent;
using Npgsql;
using Toolshed.Api.Infrastructure;
using Toolshed.Tests.Infrastructure;

[assembly: AssemblyFixture(typeof(TestDatabasePool))]

namespace Toolshed.Tests.Infrastructure;

/// <summary>A scratch PostgreSQL database on the development server, named <c>toolshed_test_NN</c>.</summary>
public sealed class TestDatabase(string url)
{
    /// <summary>libpq URI of the scratch database.</summary>
    public string Url { get; } = url;

    public string ConnectionString => DatabaseUrl.ToConnectionString(Url, maxPoolSize: 5);

    /// <summary>Returns the database to the state of a freshly created one: no tables, no data (run contract §1).</summary>
    public async Task WipeAsync()
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("DROP SCHEMA public CASCADE; CREATE SCHEMA public;", conn);
        await cmd.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// Hands out scratch databases to test classes. Creating and dropping a database per class is slow (a drop forces
/// a checkpoint), so a fixed set of databases is kept on the development server and reused, within a run and
/// across runs. Each is wiped when leased. A test run claims a slot with a session advisory lock, so concurrent
/// runs never share a database.
/// </summary>
public sealed class TestDatabasePool : IAsyncDisposable
{
    private const long SlotLockBase = 0x7E57_0000;

    private static readonly string AdminUrl = Environment.GetEnvironmentVariable("DATABASE_URL")
        ?? throw new InvalidOperationException("DATABASE_URL must point at the development database.");

    private static readonly ConcurrentBag<TestDatabase> Free = [];
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static NpgsqlConnection? _lockConnection;
    private static int _nextSlot;

    public static async Task<TestDatabase> LeaseAsync()
    {
        var database = Free.TryTake(out var free) ? free : await ClaimNewSlotAsync();
        await database.WipeAsync();
        return database;
    }

    /// <summary>Hands a database back once nothing is connected to it any more.</summary>
    public static void Return(TestDatabase database) => Free.Add(database);

    public async ValueTask DisposeAsync()
    {
        // Closing the session releases the slot locks; the databases stay for the next run.
        if (_lockConnection is not null) await _lockConnection.DisposeAsync();
    }

    private static async Task<TestDatabase> ClaimNewSlotAsync()
    {
        await Gate.WaitAsync();
        try
        {
            _lockConnection ??= await OpenAdminAsync();
            while (true)
            {
                var slot = ++_nextSlot;
                await using var tryLock = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", _lockConnection);
                tryLock.Parameters.AddWithValue("key", SlotLockBase + slot);
                if (!(bool)(await tryLock.ExecuteScalarAsync())!) continue;

                var name = $"toolshed_test_{slot:D2}";
                await EnsureExistsAsync(name);
                return new TestDatabase(new UriBuilder(AdminUrl) { Path = "/" + name }.Uri.ToString());
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task EnsureExistsAsync(string name)
    {
        await using var conn = await OpenAdminAsync();
        await using var exists = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)", conn);
        exists.Parameters.AddWithValue("name", name);
        if ((bool)(await exists.ExecuteScalarAsync())!) return;

        await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", conn);
        await create.ExecuteNonQueryAsync();
        // Scratch databases need no crash durability; not waiting for WAL flushes makes commits much faster.
        await using var tune = new NpgsqlCommand($"ALTER DATABASE \"{name}\" SET synchronous_commit = off", conn);
        await tune.ExecuteNonQueryAsync();
    }

    private static async Task<NpgsqlConnection> OpenAdminAsync()
    {
        var conn = new NpgsqlConnection(DatabaseUrl.ToConnectionString(AdminUrl, maxPoolSize: 2));
        await conn.OpenAsync();
        return conn;
    }
}
