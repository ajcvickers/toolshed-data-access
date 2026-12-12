using Npgsql;
using Toolshed.Infrastructure.Database;

namespace Toolshed.Tests.Infrastructure;

/// <summary>
/// A scratch database next to the development database named by DATABASE_URL, leased from a fixed set
/// (<c>toolshed_t_00</c>, <c>toolshed_t_01</c>, …) for the life of one test class.
/// <para>
/// Databases are reused, never dropped: on the development server, dropping a database can be slow and can hold up other
/// connections (stage-1 v0.9, C-12). A lease is a session-level advisory lock on the development database, held on a
/// dedicated connection until disposal, so parallel test classes and concurrent test runs never share a database. A leased
/// database is emptied (its <c>public</c> schema dropped and recreated) before use; a slot's database is created the first
/// time any run needs it.
/// </para>
/// </summary>
public sealed class ScratchDatabase : IAsyncDisposable
{
    private const int Slots = 32;

    // The first key of the two-key advisory lock; the second is the slot number.
    private const int LeaseLockKey = 0x7E57DB;

    private readonly NpgsqlConnection _lease;

    private ScratchDatabase(NpgsqlConnection lease, string url)
    {
        _lease = lease;
        Url = url;
    }

    /// <summary>A libpq URI for the scratch database, in the same form the run contract passes to the server.</summary>
    public string Url { get; }

    public static async Task<ScratchDatabase> CreateAsync()
    {
        var devUrl = Environment.GetEnvironmentVariable("DATABASE_URL")
            ?? throw new InvalidOperationException("DATABASE_URL must point at the development database.");
        var adminConnectionString =
            new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString(devUrl)) { Pooling = false }.ConnectionString;

        for (var slot = 0; slot < Slots; slot++)
        {
            var lease = new NpgsqlConnection(adminConnectionString);
            await lease.OpenAsync();
            if (!await TryLockAsync(lease, slot))
            {
                await lease.DisposeAsync();
                continue;
            }

            var name = $"toolshed_t_{slot:D2}";
            await EnsureEmptyAsync(lease, adminConnectionString, name);
            var scratchUrl = new UriBuilder(new Uri(devUrl)) { Path = "/" + name }.Uri.ToString();
            return new ScratchDatabase(lease, scratchUrl);
        }
        throw new InvalidOperationException($"All {Slots} scratch databases are leased.");
    }

    private static async Task<bool> TryLockAsync(NpgsqlConnection lease, int slot)
    {
        await using var command = new NpgsqlCommand("select pg_try_advisory_lock(@key, @slot)", lease);
        command.Parameters.AddWithValue("key", LeaseLockKey);
        command.Parameters.AddWithValue("slot", slot);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Creates the database if this slot has never been used, otherwise empties it.</summary>
    private static async Task EnsureEmptyAsync(NpgsqlConnection lease, string adminConnectionString, string name)
    {
        await using (var exists = new NpgsqlCommand("select exists (select 1 from pg_database where datname = @name)", lease))
        {
            exists.Parameters.AddWithValue("name", name);
            if (!(bool)(await exists.ExecuteScalarAsync())!)
            {
                await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", lease);
                await create.ExecuteNonQueryAsync();
                return;
            }
        }

        // Sessions a previous lessee left behind (an in-process server's pool) would hold locks on the schema.
        await using (var terminate = new NpgsqlCommand(
            "select pg_terminate_backend(pid) from pg_stat_activity where datname = @name and usename = current_user", lease))
        {
            terminate.Parameters.AddWithValue("name", name);
            await terminate.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = name };
        await using var scratch = new NpgsqlConnection(builder.ConnectionString);
        await scratch.OpenAsync();
        await using var empty = new NpgsqlCommand("drop schema public cascade; create schema public", scratch);
        await empty.ExecuteNonQueryAsync();
    }

    /// <summary>Ends the lease. The database stays, to be emptied by its next lessee.</summary>
    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await _lease.DisposeAsync(); // closing the session releases its advisory lock
    }
}
