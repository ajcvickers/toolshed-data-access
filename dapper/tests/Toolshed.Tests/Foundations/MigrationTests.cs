using Dapper;
using Npgsql;
using Toolshed.Infrastructure.Database;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Foundations;

public class MigrationTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task Startup_creates_schema_and_is_idempotent()
    {
        Assert.Equal(200, (int)(await app.Anonymous().GetAsync("/health")).StatusCode);

        // A second server against the same database re-runs startup, as a restart would.
        await using (var second = app.WithWebHostBuilder(_ => { }))
        {
            Assert.Equal(200, (int)(await second.CreateClient().GetAsync("/health")).StatusCode);
        }

        await using var connection = new NpgsqlConnection(DatabaseUrl.ToConnectionString(app.Database.Url));
        var versions = (await connection.QueryAsync<string>("select version from schema_migrations order by version")).ToList();
        // Every embedded migration, each recorded once.
        var embedded = typeof(Migrator).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("Toolshed.Infrastructure.Database.Migrations.", StringComparison.Ordinal))
            .Select(n => n["Toolshed.Infrastructure.Database.Migrations.".Length..^".sql".Length])
            .Order(StringComparer.Ordinal);
        Assert.Equal(embedded, versions);
        Assert.Equal("0001_foundations", versions[0]);
    }
}
