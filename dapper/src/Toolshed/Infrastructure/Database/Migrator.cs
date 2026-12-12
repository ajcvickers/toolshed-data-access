using System.Reflection;
using Dapper;
using Npgsql;

namespace Toolshed.Infrastructure.Database;

/// <summary>
/// OPS-2: creates or upgrades the database structures on startup. Migrations are the embedded
/// <c>Migrations/NNNN_name.sql</c> files, applied once each, in name order, each in its own transaction.
/// </summary>
public static class Migrator
{
    // Any constant works; it only has to be the same for every server process sharing a database.
    private const long AdvisoryLockKey = 0x70_01_5E_D0;

    private const string ResourcePrefix = "Toolshed.Infrastructure.Database.Migrations.";

    public static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync("select pg_advisory_lock(@AdvisoryLockKey)", new { AdvisoryLockKey });
        try
        {
            await connection.ExecuteAsync("""
                create table if not exists schema_migrations (
                    version text primary key,
                    applied_at timestamptz not null default now()
                )
                """);
            var applied = (await connection.QueryAsync<string>("select version from schema_migrations")).ToHashSet();

            foreach (var (version, sql) in LoadMigrations().Where(m => !applied.Contains(m.Version)))
            {
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await connection.ExecuteAsync(sql, transaction: transaction);
                await connection.ExecuteAsync(
                    "insert into schema_migrations (version) values (@version)", new { version }, transaction);
                await transaction.CommitAsync(cancellationToken);
            }
        }
        finally
        {
            await connection.ExecuteAsync("select pg_advisory_unlock(@AdvisoryLockKey)", new { AdvisoryLockKey });
        }
    }

    private static IEnumerable<(string Version, string Sql)> LoadMigrations()
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
                     .Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            yield return (name[ResourcePrefix.Length..^".sql".Length], reader.ReadToEnd());
        }
    }
}
