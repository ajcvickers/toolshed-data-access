using Npgsql;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Applies the embedded <c>Migrations/NNNN_*.sql</c> scripts that have not run yet, in name order, one
/// transaction per script (OPS-2). An advisory lock keeps concurrent starts from racing.
/// </summary>
public static class Migrator
{
    private const long LockKey = 7101;
    private const string ResourcePrefix = "Toolshed.Api.Migrations.";

    /// <summary>Applies <paramref name="scripts"/> (by default, every embedded script) that have not run yet.</summary>
    public static async Task RunAsync(
        NpgsqlDataSource dataSource, CancellationToken ct, IEnumerable<(string Name, string Sql)>? scripts = null)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await Unbounded(conn.Sql("SELECT pg_advisory_lock(@key)", null, ("key", LockKey))).ExecuteNonQueryAsync(ct);
        try
        {
            await conn.Sql("""
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    name       text PRIMARY KEY,
                    applied_at timestamptz NOT NULL DEFAULT now()
                )
                """).ExecuteNonQueryAsync(ct);

            var applied = new HashSet<string>();
            await using (var reader = await conn.Sql("SELECT name FROM schema_migrations").ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct))
                    applied.Add(reader.GetString(0));

            foreach (var (name, sql) in (scripts ?? EmbeddedScripts()).Where(s => !applied.Contains(s.Name)))
            {
                await using var tx = await conn.BeginTransactionAsync(ct);
                await Unbounded(conn.Sql(sql, tx)).ExecuteNonQueryAsync(ct);
                await conn.Sql("INSERT INTO schema_migrations (name) VALUES (@name)", tx, ("name", name))
                    .ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
            }
        }
        finally
        {
            await conn.Sql("SELECT pg_advisory_unlock(@key)", null, ("key", LockKey)).ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Removes the command timeout (30 s by default): a script on a large table, or the wait for another instance's
    /// migrations, may take longer, and a timeout would fail every start the same way.
    /// </summary>
    private static NpgsqlCommand Unbounded(NpgsqlCommand command)
    {
        command.CommandTimeout = 0;
        return command;
    }

    /// <summary>The embedded <c>Migrations/*.sql</c> scripts, in the order they apply.</summary>
    public static IEnumerable<(string Name, string Sql)> EmbeddedScripts()
    {
        var assembly = typeof(Migrator).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
                     .Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            yield return (resource[ResourcePrefix.Length..], reader.ReadToEnd());
        }
    }
}
