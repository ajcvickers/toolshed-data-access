using Dapper;
using Npgsql;
using Toolshed.Infrastructure.Database;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Idempotency;

/// <summary>
/// The stored response and the work it describes commit together, and a claim left by a server that stopped mid-request
/// doesn't block its key after a restart (IDEM-2, IDEM-6). Today is 2030-03-01.
/// </summary>
public class IdempotencyDurabilityTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<NpgsqlConnection> ConnectAsync()
    {
        var connection = new NpgsqlConnection(DatabaseUrl.ToConnectionString(app.Database.Url));
        await connection.OpenAsync();
        return connection;
    }

    private Task<HttpResponseMessage> PayAsync(HttpClient client, string key) =>
        client.PostKeyedAsync($"/members/{_member.Id}/payments", """{"amountCents":100}""", key);

    [Fact]
    public async Task When_the_response_cannot_be_stored_the_payment_is_not_made_either()
    {
        await using var connection = await ConnectAsync();
        await connection.ExecuteAsync("""
            create function fail_store() returns trigger language plpgsql as $$
            begin if new.completed then raise exception 'injected failure'; end if; return new; end $$;
            create trigger fail_store before update on idempotency_keys for each row execute function fail_store();
            """);
        try
        {
            Assert.Equal(500, (int)(await PayAsync(app.As(_staff), "store-fails")).StatusCode);
            Assert.Equal(0, await app.BalanceOfAsync(_member.Id));
        }
        finally
        {
            await connection.ExecuteAsync("drop trigger fail_store on idempotency_keys; drop function fail_store();");
        }

        var retried = await PayAsync(app.As(_staff), "store-fails");

        Assert.Equal(201, (int)retried.StatusCode);
        Assert.Equal(-100, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_key_is_freed_when_the_database_connection_dies_mid_request()
    {
        // The server's own connection is killed while it inserts a payment of 777, so cleanup can't use that connection.
        await using var connection = await ConnectAsync();
        await connection.ExecuteAsync("""
            create function kill_777() returns trigger language plpgsql as $$
            begin if new.amount_cents = -777 then perform pg_terminate_backend(pg_backend_pid()); end if; return new; end $$;
            create trigger kill_777 before insert on ledger_entries for each row execute function kill_777();
            """);
        HttpResponseMessage first;
        try
        {
            first = await app.As(_staff).PostKeyedAsync($"/members/{_member.Id}/payments", """{"amountCents":777}""", "conn-lost");
        }
        finally
        {
            await connection.ExecuteAsync("drop trigger kill_777 on ledger_entries; drop function kill_777();");
        }
        Assert.Equal(500, (int)first.StatusCode);

        var retried = await app.As(_staff).PostKeyedAsync($"/members/{_member.Id}/payments", """{"amountCents":777}""", "conn-lost");

        Assert.Equal(201, (int)retried.StatusCode);
        Assert.Equal(-777, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_claim_left_by_a_stopped_server_is_freed_by_the_restart()
    {
        // What a server killed while processing the request leaves behind: a claim that never completed.
        await using (var connection = await ConnectAsync())
        {
            await connection.ExecuteAsync("""
                insert into idempotency_keys (member_id, key, fingerprint, arrived_at, completed)
                values (@member, 'orphan', '\x00'::bytea, '2030-03-01T09:00:00Z', false)
                """, new { member = _staff.Id });
        }
        await (await PayAsync(app.As(_staff), "orphan")).ShouldBeProblemAsync(422, "idempotency-key-reuse");

        await using var restarted = app.WithWebHostBuilder(_ => { });
        var client = restarted.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", _staff.ApiKey);

        Assert.Equal(201, (int)(await PayAsync(client, "orphan")).StatusCode);
        Assert.Equal(-100, await app.BalanceOfAsync(_member.Id));
    }
}
