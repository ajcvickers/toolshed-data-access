using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Support;

/// <summary>
/// A scratch database leased from a small, reused pool (toolshed_scratch_1 … _N) on the development server. Dropping a
/// database there is slow and can hold up other connections, so pool databases are never dropped: one is created the
/// first time it is needed, and emptied each time it is leased. A session advisory lock on the development database
/// marks a pool database as in use, so concurrent test runs get different ones, and a crashed run's lease ends with
/// its connection.
/// </summary>
public sealed class ScratchDatabase : IAsyncDisposable
{
    public const int PoolSize = 8;
    private const string Prefix = "toolshed_scratch_";

    private readonly NpgsqlConnection _lease;

    private ScratchDatabase(NpgsqlConnection lease, string name, string url)
    {
        _lease = lease;
        Name = name;
        Url = url;
    }

    public string Name { get; }

    /// <summary>A DATABASE_URL for the leased database.</summary>
    public string Url { get; }

    /// <summary>Leases a free pool database, creating it if needed, and empties it.</summary>
    public static async Task<ScratchDatabase> LeaseAsync(string developmentUrl)
    {
        // Unpooled: a pooled connection would return to Npgsql's pool on dispose with its session, and so its advisory
        // lock, still alive.
        var leaseConnection = new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString(developmentUrl)) { Pooling = false };
        var lease = new NpgsqlConnection(leaseConnection.ConnectionString);
        await lease.OpenAsync();
        try
        {
            for (var slot = 1; slot <= PoolSize; slot++)
            {
                if (!await TryLockAsync(lease, slot)) continue;
                var name = Prefix + slot;
                await CreateIfMissingAsync(lease, name);
                var url = WithDatabase(developmentUrl, name);
                await EmptyAsync(url);
                return new ScratchDatabase(lease, name, url);
            }
            throw new InvalidOperationException($"All {PoolSize} scratch databases are leased by other test runs.");
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    /// <summary>Ends the lease. The database and its contents stay until the next lease empties them.</summary>
    public ValueTask DisposeAsync() => _lease.DisposeAsync(); // ends the (unpooled) session, which releases its advisory lock

    private static async Task<bool> TryLockAsync(NpgsqlConnection lease, int slot)
    {
        await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtext('toolshed scratch database'), $1)", lease);
        command.Parameters.AddWithValue(slot);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static async Task CreateIfMissingAsync(NpgsqlConnection lease, string name)
    {
        await using var exists = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = $1)", lease);
        exists.Parameters.AddWithValue(name);
        if ((bool)(await exists.ExecuteScalarAsync())!) return;
        try
        {
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", lease);
            await create.ExecuteNonQueryAsync();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.DuplicateDatabase)
        {
            // Created by a run that held this slot a moment ago; ours to use now.
        }
    }

    /// <summary>Removes every table, sequence and function, leaving the database as freshly created.</summary>
    private static async Task EmptyAsync(string url)
    {
        await using var connection = new NpgsqlConnection(DatabaseUrl.ToConnectionString(url));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("DROP SCHEMA IF EXISTS public CASCADE; CREATE SCHEMA public;", connection);
        await command.ExecuteNonQueryAsync();
        await connection.CloseAsync();
        NpgsqlConnection.ClearPool(connection);
    }

    private static string WithDatabase(string developmentUrl, string name)
    {
        var uri = new Uri(developmentUrl);
        return $"{uri.Scheme}://{uri.UserInfo}@{uri.Host}:{(uri.Port > 0 ? uri.Port : 5432)}/{name}";
    }
}
