using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Toolshed.Tests.Support;
using static Toolshed.Tests.Support.ApiHelpers;

namespace Toolshed.Tests;

public class IdempotencyTests(ApiFixture fixture) : ApiTest(fixture)
{
    [Fact]
    public async Task IDEM_2_replay_same_response()
    {
        var m = await Api.NewMemberAsync();
        var first = await Api.Pay(m.Id, 500, idempotencyKey: "k1");
        var second = await Api.Pay(m.Id, 500, idempotencyKey: "k1");
        Assert.Equal(201, first.Status);
        Assert.Equal(201, second.Status);
        Assert.Equal(first.RawBody, second.RawBody);
        Assert.Equal(-500, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task IDEM_2_loan_replay_includes_location()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var body = new { toolId = t.Id, memberId = m.Id, dueDate = "2026-03-03" };
        var first = await Api.Post("/loans", body, idempotencyKey: "loan-1");
        var second = await Api.Post("/loans", body, idempotencyKey: "loan-1");
        Assert.Equal(201, second.Status);
        Assert.Equal(first.Location, second.Location);
        Assert.Equal(first.Str("id"), second.Str("id"));
        Assert.Equal("application/json", second.MediaType);
        Assert.Single((await Api.Get("/loans")).Items);
    }

    [Fact]
    public async Task IDEM_2_property_order_and_number_form_ignored()
    {
        var m = await Api.NewMemberAsync();
        var first = await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", "{\"amountCents\":500,\"note\":\"x\"}",
            ApiFixture.AdminKey, idempotencyKey: "k2");
        var second = await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", "{ \"note\" : \"x\", \"amountCents\" : 500.0 }",
            ApiFixture.AdminKey, idempotencyKey: "k2");
        Assert.Equal(first.Str("id"), second.Str("id"));
        var ignoredPropertyDiffers = await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", "{\"amountCents\":500,\"note\":\"y\"}",
            ApiFixture.AdminKey, idempotencyKey: "k2");
        Assert.Equal("idempotency-key-reuse", ignoredPropertyDiffers.ProblemType);
    }

    [Fact]
    public async Task IDEM_2_errors_are_stored()
    {
        var m = await Api.NewMemberAsync();
        var first = await Api.Pay(m.Id, 0, idempotencyKey: "k3");
        Assert.Equal(400, first.Status);
        var replay = await Api.Pay(m.Id, 0, idempotencyKey: "k3");
        Assert.Equal(400, replay.Status);
        Assert.Equal("application/problem+json", replay.MediaType);
        Assert.Equal(["amountCents"], replay.ErrorKeys);
        Assert.Equal("idempotency-key-reuse", (await Api.Pay(m.Id, 5, idempotencyKey: "k3")).ProblemType);
    }

    [Fact]
    public async Task IDEM_2_invalid_json_compared_by_bytes()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal(400, (await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", "{bad", ApiFixture.AdminKey, idempotencyKey: "k4")).Status);
        Assert.Equal(400, (await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", "{bad", ApiFixture.AdminKey, idempotencyKey: "k4")).Status);
        Assert.Equal("idempotency-key-reuse",
            (await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", "{bad ", ApiFixture.AdminKey, idempotencyKey: "k4")).ProblemType);
    }

    [Fact]
    public async Task IDEM_2_path_is_part_of_fingerprint()
    {
        var a = await Api.NewMemberAsync();
        var b = await Api.NewMemberAsync();
        await Api.Pay(a.Id, 5, idempotencyKey: "k5");
        Assert.Equal("idempotency-key-reuse", (await Api.Pay(b.Id, 5, idempotencyKey: "k5")).ProblemType);
    }

    [Fact]
    public async Task IDEM_2_keys_scoped_per_member()
    {
        var s1 = await Api.NewMemberAsync("staff");
        var s2 = await Api.NewMemberAsync("staff");
        var m = await Api.NewMemberAsync();
        Assert.Equal(201, (await Api.Pay(m.Id, 5, key: s1.Key, idempotencyKey: "shared")).Status);
        Assert.Equal(201, (await Api.Pay(m.Id, 7, key: s2.Key, idempotencyKey: "shared")).Status);
        Assert.Equal(-12, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task IDEM_2_replays_before_404_and_403()
    {
        var m = await Api.NewMemberAsync();
        var first = await Api.Pay("nope", 5, key: m.Key, idempotencyKey: "k6");
        Assert.Equal(404, first.Status);
        Assert.Equal(404, (await Api.Pay("nope", 5, key: m.Key, idempotencyKey: "k6")).Status);
        Assert.Equal("idempotency-key-reuse", (await Api.Pay(m.Id, 5, key: m.Key, idempotencyKey: "k6")).ProblemType);
    }

    [Fact]
    public async Task IDEM_2_invalid_utf8_body_with_key_is_validation()
    {
        var m = await Api.NewMemberAsync();
        var r = await Api.PostBytes($"/members/{m.Id}/payments", WithInvalidUtf8("{\"note\":\"", "\",\"amountCents\":5}"), "u1");
        Assert.Equal(400, r.Status);
    }

    [Fact]
    public async Task IDEM_2_deeply_nested_ignored_property_is_accepted_and_replayed()
    {
        var m = await Api.NewMemberAsync();
        var body = "{\"x\":" + Nested(900) + ",\"amountCents\":100}";
        var first = await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", body, Support.Api.AdminKey, idempotencyKey: "deep-1");
        var replay = await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/payments", body, Support.Api.AdminKey, idempotencyKey: "deep-1");
        Assert.Equal(201, first.Status);
        Assert.Equal(201, replay.Status);
        Assert.Equal(first.RawBody, replay.RawBody);
        Assert.Single(await Api.EntriesAsync(m.Id));
    }

    [Fact]
    public async Task IDEM_2_replay_returns_stored_snapshot_and_stored_business_error()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var body = new { toolId = t.Id, memberId = m.Id, dueDate = "2026-03-03" };
        var first = await Api.Post("/loans", body, idempotencyKey: "snap");
        Assert.Equal(200, (await Api.Return(first.Str("id"))).Status);
        var replay = await Api.Post("/loans", body, idempotencyKey: "snap");
        Assert.Equal(201, replay.Status);
        Assert.Equal(first.RawBody, replay.RawBody); // still "active": stored body, not re-rendered

        // A stored 409 replays even after the conflict is gone.
        var t2 = await Api.NewToolAsync();
        var other = await Api.WalkInOk(t2.Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        var body2 = new { toolId = t2.Id, memberId = m.Id, dueDate = "2026-03-03" };
        Assert.Equal("tool-unavailable", (await Api.Post("/loans", body2, idempotencyKey: "busy")).ProblemType);
        Assert.Equal(200, (await Api.Return(other)).Status);
        var again = await Api.Post("/loans", body2, idempotencyKey: "busy");
        Assert.Equal(409, again.Status);
        Assert.Equal("tool-unavailable", again.ProblemType);
        Assert.Equal(201, (await Api.Post("/loans", body2)).Status);
    }

    [Fact]
    public async Task IDEM_3_different_body_422()
    {
        var m = await Api.NewMemberAsync();
        await Api.Pay(m.Id, 5, idempotencyKey: "k7");
        Assert.Equal(422, (await Api.Pay(m.Id, 6, idempotencyKey: "k7")).Status);
    }

    [Fact]
    public async Task IDEM_1_invalid_key_is_validation_with_body_errors()
    {
        var m = await Api.NewMemberAsync();
        var r = await Api.Pay(m.Id, 0, idempotencyKey: "a b");
        Assert.Equal(["Idempotency-Key", "amountCents"], r.ErrorKeys);
        Assert.Equal(["Idempotency-Key"], (await Api.Pay(m.Id, 5, idempotencyKey: new string('k', 101))).ErrorKeys);
        Assert.Equal(201, (await Api.Pay(m.Id, 5, idempotencyKey: new string('k', 100))).Status);
        var loan = await Api.Post("/loans", new { }, idempotencyKey: "é");
        Assert.Equal(["Idempotency-Key", "dueDate", "memberId", "toolId"], loan.ErrorKeys);
    }

    [Fact]
    public async Task IDEM_1_invalid_key_loses_to_404_and_403()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal("not-found", (await Api.Pay("nope", 5, idempotencyKey: "a b")).ProblemType);
        Assert.Equal("forbidden", (await Api.Pay(m.Id, 5, key: m.Key, idempotencyKey: "a b")).ProblemType);
        Assert.Equal("forbidden", (await Api.Post("/loans", new { }, key: m.Key, idempotencyKey: "a b")).ProblemType);
    }

    [Fact]
    public async Task IDEM_1_header_ignored_elsewhere()
    {
        var r = await Api.Raw(HttpMethod.Post, "/tools",
            "{\"assetTag\":\"AB-1234\",\"name\":\"n\",\"category\":\"garden\",\"dailyFeeCents\":1,\"depositCents\":1}",
            ApiFixture.AdminKey, idempotencyKey: "a b");
        Assert.Equal(201, r.Status);
        var again = await Api.Raw(HttpMethod.Post, "/tools",
            "{\"assetTag\":\"AB-1234\",\"name\":\"n\",\"category\":\"garden\",\"dailyFeeCents\":1,\"depositCents\":1}",
            ApiFixture.AdminKey, idempotencyKey: "ok");
        Assert.Equal("duplicate-asset-tag", again.ProblemType);
    }

    [Fact]
    public async Task IDEM_4_parallel_same_key_one_effect()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var body = new { toolId = t.Id, memberId = m.Id, dueDate = "2026-03-03" };
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Api.Post("/loans", body, idempotencyKey: "burst")));
        var created = results.Where(r => r.Status == 201).ToList();
        Assert.NotEmpty(created);
        Assert.Single(created.Select(r => r.Str("id")).Distinct());
        Assert.All(results.Where(r => r.Status != 201), r => Assert.Equal("idempotency-key-in-progress", r.ProblemType));
        Assert.Single((await Api.Get("/loans")).Items);
        Assert.Equal(600, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task IDEM_5_expires_after_24h()
    {
        var m = await Api.NewMemberAsync();
        var first = await Api.Pay(m.Id, 5, idempotencyKey: "k8");
        // The arrival time is the payment's postedAt (whole seconds), so the test does not depend on how fast it runs.
        var arrival = DateTimeOffset.Parse(first.Str("postedAt"), CultureInfo.InvariantCulture);
        await Api.SetClockAsync(Stamp(arrival.AddHours(24).AddSeconds(-1)));
        Assert.Equal(first.Str("id"), (await Api.Pay(m.Id, 5, idempotencyKey: "k8")).Str("id"));
        await Api.SetClockAsync(Stamp(arrival.AddHours(24)));
        var after = await Api.Pay(m.Id, 6, idempotencyKey: "k8");
        Assert.Equal(201, after.Status);
        Assert.NotEqual(first.Str("id"), after.Str("id"));
        Assert.Equal(after.Str("id"), (await Api.Pay(m.Id, 6, idempotencyKey: "k8")).Str("id"));
    }

    [Fact]
    public async Task IDEM_5_expired_key_one_second_before_still_reuse_422()
    {
        var m = await Api.NewMemberAsync();
        await Api.SetClockAsync("2026-03-01T10:00:00Z");
        Assert.Equal(201, (await Api.Pay(m.Id, 5, idempotencyKey: "ex")).Status);
        await Api.SetClockAsync("2026-03-02T09:59:58Z");
        Assert.Equal("idempotency-key-reuse", (await Api.Pay(m.Id, 6, idempotencyKey: "ex")).ProblemType);
    }

    [Fact]
    public async Task IDEM_6_stored_keys_survive_a_restart()
    {
        var m = await Api.NewMemberAsync();
        var first = await Api.Pay(m.Id, 5, idempotencyKey: "k9");
        await Fixture.RestartAsync();
        Assert.Equal(first.Str("id"), (await Api.Pay(m.Id, 5, idempotencyKey: "k9")).Str("id"));
    }

    [Fact]
    public async Task IDEM_6_reset_clears_keys()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal(201, (await Api.Pay(m.Id, 5, idempotencyKey: "rk")).Status);
        Assert.Equal(1, await StoredKeysAsync());
        // Checked in the database: after a reset every caller is new, so a reused key would look fresh either way.
        Assert.Equal(204, (await Api.Post("/_test/reset", key: null)).Status);
        Assert.Equal(0, await StoredKeysAsync());
    }

    private async Task<int> StoredKeysAsync()
    {
        await using var scope = Fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<Toolshed.Api.Data.ToolshedDb>().IdempotencyRecords.CountAsync();
    }

    [Fact]
    public async Task IDEM_2_fingerprint_uses_the_path_as_received()
    {
        var m = await Api.NewMemberAsync();
        // The same member id with its first character percent-encoded: a different spelling of the same path.
        var spelled = "%" + ((int)m.Id[0]).ToString("X2", CultureInfo.InvariantCulture) + m.Id[1..];
        Assert.Equal(m.Id, (await Api.Get($"/members/{spelled}")).Str("id"));

        Assert.Equal(201, (await Api.Pay(m.Id, 5, idempotencyKey: "spelled")).Status);
        var r = await Api.Pay(spelled, 5, idempotencyKey: "spelled");
        Assert.Equal(422, r.Status);
        Assert.Equal("idempotency-key-reuse", r.ProblemType);
        Assert.Equal(-5, await Api.BalanceAsync(m.Id));

        // Without the key, the differently spelled path posts the payment to the same member.
        Assert.Equal(201, (await Api.Pay(spelled, 7)).Status);
        Assert.Equal(-12, await Api.BalanceAsync(m.Id));
    }
}

public class IdempotencyFailureTests(ApiFixture fixture) : ApiTest(fixture)
{
    [Fact]
    public async Task IDEM_3_concurrent_requests_with_one_key_and_different_bodies_get_201_and_422()
    {
        var m = await Api.NewMemberAsync();
        for (var pair = 0; pair < 30; pair++)
        {
            var key = "pair-" + pair;
            var responses = await Task.WhenAll(Api.Pay(m.Id, 5, idempotencyKey: key), Api.Pay(m.Id, 6, idempotencyKey: key));
            Assert.Equal([201, 422], responses.Select(r => r.Status).Order().ToArray());
        }
    }

    [Fact]
    public async Task IDEM_5_concurrent_reuses_of_an_expired_key_with_different_bodies_get_201_and_422()
    {
        var m = await Api.NewMemberAsync();
        for (var pair = 0; pair < 10; pair++) Assert.Equal(201, (await Api.Pay(m.Id, 1, idempotencyKey: "old-" + pair)).Status);
        await Api.SetClockAsync("2026-03-02T10:00:01Z"); // 24 h after the first use, and more
        for (var pair = 0; pair < 10; pair++)
        {
            var key = "old-" + pair;
            var responses = await Task.WhenAll(Api.Pay(m.Id, 5, idempotencyKey: key), Api.Pay(m.Id, 6, idempotencyKey: key));
            Assert.Equal([201, 422], responses.Select(r => r.Status).Order().ToArray());
        }
    }

    [Fact]
    public async Task IDEM_4_two_hundred_concurrent_requests_each_with_its_own_key_all_succeed()
    {
        var m = await Api.NewMemberAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, 200).Select(i => Api.Pay(m.Id, 1, idempotencyKey: "own-" + i)));
        Assert.All(responses, r => Assert.Equal(201, r.Status));
        Assert.Equal(-200, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task IDEM_1_invalid_key_outranks_the_business_rule_403_for_a_suspended_member()
    {
        var m = await Api.NewMemberAsync();
        await Api.SuspendAsync(m.Id);
        var walkIn = await Api.Post("/loans", new { toolId = (await Api.NewToolAsync()).Id, memberId = m.Id, dueDate = "2026-03-03" },
            idempotencyKey: "a b");
        Assert.Equal(["Idempotency-Key"], walkIn.ErrorKeys); // RES-3 rule 2 is a business rule (step 9), despite its 403
    }

    [Fact]
    public async Task IDEM_1_invalid_key_outranks_business_rules_and_leaves_no_side_effects()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync(new { condition = "broken" });
        var walkIn = await Api.Post("/loans", new { toolId = t.Id, memberId = m.Id, dueDate = "2026-03-03" },
            idempotencyKey: "a b");
        Assert.Equal(["Idempotency-Key"], walkIn.ErrorKeys); // not tool-unavailable (GEN-8 step 7 before step 9)

        var ok = await Api.NewToolAsync();
        var wouldSucceed = await Api.Post("/loans", new { toolId = ok.Id, memberId = m.Id, dueDate = "2026-03-03" },
            idempotencyKey: "a b");
        Assert.Equal(["Idempotency-Key"], wouldSucceed.ErrorKeys);
        Assert.Equal(0, (await Api.Get("/loans")).Json.GetProperty("items").GetArrayLength());
        Assert.Equal(0, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task IDEM_2_a_failure_after_the_work_is_saved_stores_nothing_and_a_retry_does_the_work_once()
    {
        var m = await Api.NewMemberAsync();
        SaveFaults.Instance.ArmOnce<Toolshed.Api.Data.LedgerEntry>();
        Assert.Equal(500, (await Api.Pay(m.Id, 5, idempotencyKey: "crash-1")).Status);

        var retry = await Api.Pay(m.Id, 5, idempotencyKey: "crash-1");
        Assert.Equal(201, retry.Status);
        Assert.Equal(-5, await Api.BalanceAsync(m.Id));
    }

    [Fact]
    public async Task IDEM_6_a_claim_left_by_a_crashed_request_does_not_block_the_key()
    {
        var m = await Api.NewMemberAsync();
        var adminId = (await Api.Get("/members/me")).Str("id");
        var path = $"/members/{m.Id}/payments";
        var fingerprint = Toolshed.Api.Infrastructure.IdempotencyFilter.Fingerprint(
            "POST", path, System.Text.Encoding.UTF8.GetBytes("{\"amountCents\":5}"));
        // What a request that died mid-way leaves behind: a claim that is not completed and that nobody holds.
        await using (var connection = new Npgsql.NpgsqlConnection(
                         Toolshed.Api.Infrastructure.DatabaseUrl.ToConnectionString(Fixture.ScratchDatabaseUrl)))
        {
            await connection.OpenAsync();
            await using var insert = new Npgsql.NpgsqlCommand(
                "INSERT INTO idempotency_records (member_id, key, fingerprint, completed, created_at) " +
                "VALUES ($1, 'orphan', $2, false, '2026-03-01T10:00:00Z')", connection);
            insert.Parameters.AddWithValue(adminId);
            insert.Parameters.AddWithValue(fingerprint);
            await insert.ExecuteNonQueryAsync();
        }

        Assert.Equal(201, (await Api.Pay(m.Id, 5, idempotencyKey: "orphan")).Status);
        Assert.Equal(-5, await Api.BalanceAsync(m.Id));
    }
}
