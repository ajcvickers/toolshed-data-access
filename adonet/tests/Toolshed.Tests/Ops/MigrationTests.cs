using Npgsql;
using Toolshed.Api.Infrastructure;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Ops;

/// <summary>OPS-2: upgrading a database that an earlier release created and filled.</summary>
public class MigrationTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private const string OldCursor = "0123456789abcdef0123456789abcdef";

    private async Task WipeSchemaAsync(NpgsqlDataSource dataSource)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        await conn.ExecAsync("DROP SCHEMA public CASCADE; CREATE SCHEMA public;");
    }

    [Fact]
    public async Task OPS2_upgrade_applies_only_new_scripts_and_keeps_existing_cursors_working()
    {
        var all = Migrator.EmbeddedScripts().ToList();
        var initialRelease = all.Take(1).ToList();
        Assert.Equal(["0001_initial.sql"], initialRelease.Select(s => s.Name));

        await using (var dataSource = NpgsqlDataSource.Create(Fixture.Database.ConnectionString))
        {
            await WipeSchemaAsync(dataSource);
            await Migrator.RunAsync(dataSource, CancellationToken.None, initialRelease);

            // State as the first release left it: two tools and a cursor issued after the first by name.
            await using var conn = await dataSource.OpenConnectionAsync();
            await conn.ExecAsync($"""
                INSERT INTO tools (id, asset_tag, name, category, condition, daily_fee_cents, deposit_cents, created_at)
                VALUES ('0001', 'OLD-1', 'Anvil', 'other', 'good', 100, 0, '2030-01-01T00:00:00Z'),
                       ('0002', 'OLD-2', 'Drill', 'power-tools', 'good', 100, 0, '2030-01-01T00:00:00Z');
                INSERT INTO page_cursors (id, endpoint, filter_key, last_key, last_id, created_at)
                VALUES ('{OldCursor}', 'tools', '{"{}"}', 'anvil', '0001', '2030-01-01T00:00:00Z');
                """);
        }

        await Fixture.RestartAsync(); // migrates the rest on startup

        var page = await Api.GetJsonAsync($"/tools?limit=1&cursor={OldCursor}");
        Assert.Equal(["0002"], page.GetProperty("items").EnumerateArray().Select(ApiClient.Id));
        // The old cursor has no boundary hash, so the same boundary gets a new cursor once, which is then reused.
        var issued = (await Api.GetJsonAsync("/tools?limit=1")).GetProperty("nextCursor").GetString();
        Assert.NotEqual(OldCursor, issued);
        Assert.Equal(issued, (await Api.GetJsonAsync("/tools?limit=1")).GetProperty("nextCursor").GetString());
        Assert.Equal((long)all.Count, (long)(await Fixture.ScalarAsync("SELECT count(*) FROM schema_migrations"))!);
    }

    [Fact]
    public async Task OPS2_inserts_from_the_previous_release_still_work_on_the_new_schema()
    {
        // What a rolled-back or still-running older binary writes: it doesn't know the columns added since.
        await Fixture.ExecAsync($"""
            INSERT INTO page_cursors (id, endpoint, filter_key, last_key, last_id, created_at)
            VALUES ('{OldCursor}', 'tools', '{"{}"}', 'anvil', '0001', '2030-01-01T00:00:00Z');
            INSERT INTO idempotency_records (member_id, key, fingerprint, created_at, state)
            VALUES ('someone', 'old-binary', 'f', '2030-01-01T00:00:00Z', 'in-progress');
            """);

        Assert.Equal(2L, (long)(await Fixture.ScalarAsync(
            "SELECT (SELECT count(*) FROM page_cursors) + (SELECT count(*) FROM idempotency_records WHERE claim_id IS NOT NULL)"))!);
    }

    [Fact]
    public async Task OPS2_concurrent_starts_migrate_an_empty_database_once()
    {
        await using (var dataSource = NpgsqlDataSource.Create(Fixture.Database.ConnectionString))
        {
            await WipeSchemaAsync(dataSource);

            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Migrator.RunAsync(dataSource, CancellationToken.None)));
        }

        Assert.Equal((long)Migrator.EmbeddedScripts().Count(),
            (long)(await Fixture.ScalarAsync("SELECT count(*) FROM schema_migrations"))!);
        await Fixture.RestartAsync();
        Assert.Equal(200, (int)(await Api.GetAsync("/members/me", ApiClient.AdminKey)).StatusCode);
    }
}
