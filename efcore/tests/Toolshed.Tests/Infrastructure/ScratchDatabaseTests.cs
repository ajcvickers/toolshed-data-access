using Npgsql;
using Toolshed.Api.Infrastructure;
using Toolshed.Tests.Support;

namespace Toolshed.Tests.Infrastructure;

/// <summary>The test suite's scratch databases are leased from a reused pool, never dropped (v0.9 C-12).</summary>
[Collection("Api")] // serial with the suite's own lease, so the reuse test sees its slot come back
public class ScratchDatabaseTests
{
    private static readonly string DevelopmentUrl = Environment.GetEnvironmentVariable("DATABASE_URL")
        ?? throw new InvalidOperationException("DATABASE_URL must point at the development database.");

    [Fact]
    public async Task Concurrent_leases_get_different_databases()
    {
        await using var first = await ScratchDatabase.LeaseAsync(DevelopmentUrl);
        await using var second = await ScratchDatabase.LeaseAsync(DevelopmentUrl);
        Assert.NotEqual(first.Name, second.Name);
        Assert.StartsWith("toolshed_scratch_", first.Name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_released_database_is_reused_and_comes_back_empty()
    {
        string name;
        await using (var lease = await ScratchDatabase.LeaseAsync(DevelopmentUrl))
        {
            name = lease.Name;
            await ExecuteAsync(lease.Url, "CREATE TABLE leftover (id int); CREATE SEQUENCE leftover_seq;");
            Assert.Equal(2L, await CountObjectsAsync(lease.Url));
        }

        // The lowest free slot is leased first, so the same database comes back while no other run takes it.
        await using var again = await ScratchDatabase.LeaseAsync(DevelopmentUrl);
        Assert.Equal(name, again.Name);
        Assert.Equal(0L, await CountObjectsAsync(again.Url));
    }

    [Fact]
    public async Task Disposing_a_lease_frees_its_slot_for_other_sessions()
    {
        // A pooled lease connection would go back to Npgsql's pool still holding its session advisory lock.
        var slots = new List<int>();
        await using (var first = await ScratchDatabase.LeaseAsync(DevelopmentUrl))
        await using (var second = await ScratchDatabase.LeaseAsync(DevelopmentUrl))
        {
            slots.Add(Slot(first.Name));
            slots.Add(Slot(second.Name));
        }

        // Another session (no pooling, so nothing is shared with the leases) can take both slots at once.
        var builder = new NpgsqlConnectionStringBuilder(DatabaseUrl.ToConnectionString(DevelopmentUrl)) { Pooling = false };
        await using var other = new NpgsqlConnection(builder.ConnectionString);
        await other.OpenAsync();
        foreach (var slot in slots)
        {
            await using var command = new NpgsqlCommand(
                "SELECT pg_try_advisory_lock(hashtext('toolshed scratch database'), $1)", other);
            command.Parameters.AddWithValue(slot);
            Assert.True((bool)(await command.ExecuteScalarAsync())!, $"slot {slot} is still locked after its lease ended");
        }
    }

    private static int Slot(string name) =>
        int.Parse(name["toolshed_scratch_".Length..], System.Globalization.CultureInfo.InvariantCulture);

    private static async Task ExecuteAsync(string url, string sql)
    {
        await using var connection = new NpgsqlConnection(DatabaseUrl.ToConnectionString(url));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountObjectsAsync(string url)
    {
        await using var connection = new NpgsqlConnection(DatabaseUrl.ToConnectionString(url));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'public'",
            connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
