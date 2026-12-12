using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Toolshed.Api.Infrastructure;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Idempotency;

/// <summary>Idempotency when the database or the process fails partway through a request.</summary>
public class IdempotencyRecoveryTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private const string PaymentBody = """{"amountCents": 300}""";

    private static Dictionary<string, string> Key(string key) => new() { ["Idempotency-Key"] = key };

    private Task<HttpResponseMessage> PayAsync(string memberId, string key) =>
        Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, rawBody: PaymentBody, headers: Key(key));

    private async Task<long> BalanceAsync(string memberId) =>
        (await Api.GetJsonAsync($"/members/{memberId}")).GetProperty("balanceCents").GetInt64();

    [Fact]
    public async Task IDEM2_the_stored_response_commits_with_the_change_so_a_failed_store_leaves_no_effect()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await Fixture.ExecAsync("""
            CREATE FUNCTION fail_store() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'store failed'; END $$;
            CREATE TRIGGER fail_store BEFORE INSERT OR UPDATE ON idempotency_records
            FOR EACH ROW WHEN (NEW.state = 'complete') EXECUTE FUNCTION fail_store();
            """);
        try
        {
            Assert.Equal(500, (int)(await PayAsync(memberId, "fragile")).StatusCode);
        }
        finally
        {
            await Fixture.ExecAsync("DROP TRIGGER fail_store ON idempotency_records; DROP FUNCTION fail_store();");
        }

        Assert.Equal(0, await BalanceAsync(memberId));
        Assert.Equal(201, (int)(await PayAsync(memberId, "fragile")).StatusCode);
        Assert.Equal(201, (int)(await PayAsync(memberId, "fragile")).StatusCode);
        Assert.Equal(-300, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task IDEM6_a_key_left_in_progress_by_a_crashed_server_is_taken_over()
    {
        await StartAtAsync("2030-03-01T09:00:00Z");
        var adminId = ApiClient.Id(await Api.GetJsonAsync("/members/me"));
        var (memberId, _) = await Api.CreateMemberAsync();
        var fingerprint = CanonicalJson.Fingerprint("POST", $"/members/{memberId}/payments",
            await RequestBodyOf(PaymentBody));
        await Fixture.ExecAsync("""
            INSERT INTO idempotency_records (member_id, key, fingerprint, created_at, state)
            VALUES (@member, 'crashed', @fingerprint, '2030-03-01T09:00:00Z', 'in-progress')
            """, ("member", adminId), ("fingerprint", fingerprint));

        Assert.Equal(201, (int)(await PayAsync(memberId, "crashed")).StatusCode);
        Assert.Equal(201, (int)(await PayAsync(memberId, "crashed")).StatusCode);
        Assert.Equal(-300, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task IDEM3_a_different_body_arriving_before_the_first_claim_is_written_is_422()
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        // Hold the first request between taking its key and writing its claim: the table lock blocks the claim's
        // INSERT but not the reads.
        await using var blocker = new NpgsqlConnection(Fixture.Database.ConnectionString);
        await blocker.OpenAsync();
        var hold = await blocker.BeginTransactionAsync();
        await new NpgsqlCommand("LOCK TABLE idempotency_records IN SHARE ROW EXCLUSIVE MODE", blocker, hold).ExecuteNonQueryAsync();
        Task<HttpResponseMessage> first, second;
        try
        {
            first = PayAsync(memberId, "racing");
            await WaitUntilAsync(async () => (long)(await Fixture.ScalarAsync($"""
                SELECT count(*) FROM pg_locks
                WHERE locktype = 'advisory' AND granted AND NOT (classid = 0 AND objid IN (7101, 7102))
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """))! > 0);
            second = Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey,
                rawBody: """{"amountCents": 301}""", headers: Key("racing"));
            await Task.Delay(300);
        }
        finally
        {
            await hold.RollbackAsync();
        }

        Assert.Equal(201, (int)(await first).StatusCode);
        await Problem.AssertAsync(await second, 422, "idempotency-key-reuse");
    }

    [Fact]
    public async Task IDEM4_a_dying_request_cannot_release_the_claim_of_the_request_that_took_its_key_over()
    {
        var idempotency = Fixture.Services.GetRequiredService<Toolshed.Api.Infrastructure.Idempotency>();
        var caller = new Caller("caller-1", Role.Staff, Suspended: false);
        var takeoverEntered = new TaskCompletionSource();
        var takeoverGate = new TaskCompletionSource();
        Task<ApiResult>? takeover = null;

        // The first request loses its database session mid-run. Before its failure unwinds, a repeat takes the key
        // over (the session's lock died with it). The dying request then releases its claim on the way out.
        var dying = RunAsync(idempotency, caller, async (conn, tx) =>
        {
            var pid = await conn.ScalarAsync<int>("SELECT pg_backend_pid()", tx);
            await Fixture.ExecAsync("SELECT pg_terminate_backend(@pid)", ("pid", pid));
            await WaitUntilAsync(async () =>
                (long)(await Fixture.ScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE pid = @pid", ("pid", pid)))! == 0);
            takeover = RunAsync(idempotency, caller, async (_, _) =>
            {
                takeoverEntered.SetResult();
                await takeoverGate.Task;
                return ApiResult.Created(new { ok = true });
            });
            await takeoverEntered.Task;
            throw new InvalidOperationException("connection lost");
        });
        await Assert.ThrowsAnyAsync<Exception>(() => dying);
        takeoverGate.SetResult();

        Assert.Equal(201, (await takeover!).Status);
        Assert.Equal("complete", await Fixture.ScalarAsync("SELECT state FROM idempotency_records WHERE key = 'dying'"));
    }

    [Fact]
    public async Task IDEM1_without_a_key_a_handler_that_returns_a_5xx_commits_nothing()
    {
        var idempotency = Fixture.Services.GetRequiredService<Toolshed.Api.Infrastructure.Idempotency>();
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/loans";
        context.Request.Body = new MemoryStream("{}"u8.ToArray());

        var result = await idempotency.RunAsync(context, await RequestBody.ReadAsync(context.Request),
            new Caller("caller-1", Role.Staff, Suspended: false), async (conn, tx) =>
            {
                await conn.ExecAsync("""
                    INSERT INTO idempotency_records (member_id, key, fingerprint, created_at, state)
                    VALUES ('probe', 'probe', 'f', '2030-01-01T00:00:00Z', 'complete')
                    """, tx);
                return ApiResult.InternalError();
            });

        Assert.Equal(500, result.Status);
        Assert.Equal(0L, (long)(await Fixture.ScalarAsync("SELECT count(*) FROM idempotency_records"))!);
    }

    private static async Task<ApiResult> RunAsync(
        Toolshed.Api.Infrastructure.Idempotency idempotency, Caller caller,
        Func<NpgsqlConnection, NpgsqlTransaction, Task<ApiResult>> handler)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/loans";
        context.Request.Headers["Idempotency-Key"] = "dying";
        context.Request.Body = new MemoryStream("{}"u8.ToArray());
        return await idempotency.RunAsync(context, await RequestBody.ReadAsync(context.Request), caller, handler);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await condition()) return;
            await Task.Delay(25);
        }

        Assert.Fail("Timed out waiting for the condition.");
    }

    private static async Task<RequestBody> RequestBodyOf(string json)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        return await RequestBody.ReadAsync(context.Request);
    }
}
