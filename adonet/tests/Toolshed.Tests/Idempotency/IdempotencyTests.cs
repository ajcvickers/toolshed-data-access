using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Toolshed.Api.Infrastructure;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Idempotency;

public class IdempotencyTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private static Dictionary<string, string> Key(string key) => new() { ["Idempotency-Key"] = key };

    private Task<HttpResponseMessage> PayAsync(string memberId, string key, string body = """{"amountCents": 300}""", string apiKey = ApiClient.AdminKey) =>
        Api.PostAsync($"/members/{memberId}/payments", apiKey, rawBody: body, headers: Key(key));

    private async Task<int> PaymentCountAsync(string memberId) => (await EntriesAsync(memberId, "payment")).Count;

    [Fact]
    public async Task IDEM2_replay_returns_stored_status_body_and_location_without_side_effects()
    {
        var toolId = await ToolAsync();
        var (memberId, _) = await Api.CreateMemberAsync();
        var body = new { toolId, memberId, dueDate = Day(2) };

        var first = await Api.PostAsync("/loans", ApiClient.AdminKey, body, headers: Key("walk-1"));
        var second = await Api.PostAsync("/loans", ApiClient.AdminKey, body, headers: Key("walk-1"));

        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(201, (int)second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Equal("application/json", second.Content.Headers.ContentType!.MediaType);
        Assert.Single(await AllAsync("/loans"));
    }

    [Fact]
    public async Task IDEM2_error_responses_are_replayed_too()
    {
        var (loanId, toolId, _) = await NewLoanAsync();
        var (memberId, _) = await Api.CreateMemberAsync();
        var body = new { toolId, memberId, dueDate = Day(2) };
        await Problem.AssertAsync(await Api.PostAsync("/loans", ApiClient.AdminKey, body, headers: Key("k")), 409, "tool-unavailable");

        await ReturnAsync(loanId);

        await Problem.AssertAsync(await Api.PostAsync("/loans", ApiClient.AdminKey, body, headers: Key("k")), 409, "tool-unavailable");
        await Problem.AssertValidationAsync(await PayAsync(memberId, "v", """{"amountCents": 0}"""), "amountCents");
        await Problem.AssertValidationAsync(await PayAsync(memberId, "v", """{"amountCents": 0}"""), "amountCents");
    }

    [Fact]
    public async Task IDEM2_keys_are_scoped_to_the_caller()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        var (_, staffKey) = await Api.CreateMemberAsync("staff");

        await ApiClient.ExpectAsync(await PayAsync(memberId, "shared"), 201);
        await ApiClient.ExpectAsync(await PayAsync(memberId, "shared", apiKey: staffKey), 201);

        Assert.Equal(2, await PaymentCountAsync(memberId));
    }

    [Fact]
    public async Task IDEM2_property_order_and_number_format_give_the_same_fingerprint()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await PayAsync(memberId, "k", """{"amountCents": 300, "note": "x"}""");

        var replay = await PayAsync(memberId, "k", """{ "note":"x", "amountCents": 3.0e2 }""");

        Assert.Equal(201, (int)replay.StatusCode);
        Assert.Equal(1, await PaymentCountAsync(memberId));
    }

    [Theory]
    [InlineData("""{"amountCents": 301}""")]
    [InlineData("""{"amountCents": 300, "ignored": true}""")]
    [InlineData("not json")]
    public async Task IDEM3_same_key_with_different_body_is_422(string body)
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await PayAsync(memberId, "k");

        await Problem.AssertAsync(await PayAsync(memberId, "k", body), 422, "idempotency-key-reuse");
    }

    [Fact]
    public async Task IDEM3_same_key_on_another_path_is_422()
    {
        var (a, _) = await Api.CreateMemberAsync();
        var (b, _) = await Api.CreateMemberAsync();
        await PayAsync(a, "k");

        await Problem.AssertAsync(await PayAsync(b, "k"), 422, "idempotency-key-reuse");
    }

    [Fact]
    public async Task GEN8_idempotency_replay_comes_before_not_found_and_forbidden()
    {
        var (memberId, memberKey) = await Api.CreateMemberAsync();
        await Problem.AssertAsync(await PayAsync(memberId, "m", apiKey: memberKey), 403, "forbidden");

        await Problem.AssertAsync(await PayAsync(memberId, "m", """{"amountCents": 1}""", memberKey), 422, "idempotency-key-reuse");
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("tab\tkey")]
    [InlineData("é")]
    public async Task IDEM1_invalid_key_is_reported_with_body_errors(string key)
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        await Problem.AssertValidationAsync(await PayAsync(memberId, key, """{"amountCents": 0}"""), "Idempotency-Key", "amountCents");
    }

    [Fact]
    public async Task IDEM1_key_longer_than_100_is_invalid_and_100_is_fine()
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        await Problem.AssertValidationAsync(await PayAsync(memberId, new string('k', 101)), "Idempotency-Key");
        Assert.Equal(201, (int)(await PayAsync(memberId, new string('!', 50) + new string('~', 50))).StatusCode);
    }

    [Fact]
    public async Task IDEM1_header_is_ignored_on_other_endpoints()
    {
        var headers = Key(new string('x', 200));
        var first = await Api.PostAsync("/members", ApiClient.AdminKey, new { email = ApiClient.UniqueEmail(), displayName = "A" }, headers: headers);
        var second = await Api.PostAsync("/members", ApiClient.AdminKey, new { email = ApiClient.UniqueEmail(), displayName = "B" }, headers: headers);

        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(201, (int)second.StatusCode);
    }

    [Fact]
    public async Task IDEM4_parallel_requests_with_one_key_have_one_effect()
    {
        var toolId = await ToolAsync();
        var (memberId, _) = await Api.CreateMemberAsync();
        var body = new { toolId, memberId, dueDate = Day(2) };

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            Api.PostAsync("/loans", ApiClient.AdminKey, body, headers: Key("burst"))));

        var created = responses.Where(r => (int)r.StatusCode == 201).ToList();
        Assert.NotEmpty(created);
        Assert.Single(created.Select(r => r.Content.ReadAsStringAsync().Result).Distinct());
        foreach (var r in responses.Where(r => (int)r.StatusCode != 201))
            await Problem.AssertAsync(r, 409, "idempotency-key-in-progress");
        Assert.Single(await AllAsync("/loans"));
        Assert.Single(await EntriesAsync(memberId));
    }

    [Fact]
    public async Task IDEM5_key_expires_24_hours_after_arrival()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await PayAsync(memberId, "daily");
        var arrival = (DateTime)(await CountAsync("SELECT created_at FROM idempotency_records"))!;
        var arrivalUtc = new DateTimeOffset(DateTime.SpecifyKind(arrival, DateTimeKind.Utc));

        await Api.SetClockAsync(arrivalUtc.AddHours(24).AddSeconds(-2));
        await PayAsync(memberId, "daily");
        Assert.Equal(1, await PaymentCountAsync(memberId));

        await Api.SetClockAsync(arrivalUtc.AddHours(24).AddSeconds(1));
        Assert.Equal(201, (int)(await PayAsync(memberId, "daily", """{"amountCents": 5}""")).StatusCode);
        Assert.Equal(2, await PaymentCountAsync(memberId));
    }

    [Fact]
    public async Task IDEM5_expired_key_reused_by_a_burst_is_processed_once()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await PayAsync(memberId, "again");
        await Api.SetClockAsync(DateTimeOffset.Parse("2030-03-02T10:01:00Z"));

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PayAsync(memberId, "again")));

        Assert.All(responses, r => Assert.Contains((int)r.StatusCode, new[] { 201, 409 }));
        Assert.Equal(2, await PaymentCountAsync(memberId));
    }

    [Fact]
    public async Task IDEM6_stored_keys_survive_a_restart()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        var first = await PayAsync(memberId, "durable");

        await Fixture.RestartAsync();
        var replay = await PayAsync(memberId, "durable");

        Assert.Equal(await first.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        Assert.Equal(1, await PaymentCountAsync(memberId));
    }

    [Fact]
    public async Task OPS3_reset_deletes_idempotency_records()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await PayAsync(memberId, "k");

        await Api.ResetAsync();

        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM idempotency_records"));
    }

    [Fact]
    public async Task IDEM2_a_request_that_fails_unexpectedly_releases_its_key()
    {
        var idempotency = Fixture.Services.GetRequiredService<Toolshed.Api.Infrastructure.Idempotency>();
        var caller = new Caller("caller-1", Role.Staff, Suspended: false);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await RunAsync(idempotency, caller, () => throw new InvalidOperationException("boom")));
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM idempotency_records"));
        var server5xx = await RunAsync(idempotency, caller, () => Task.FromResult(ApiResult.InternalError()));
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM idempotency_records"));
        var retried = await RunAsync(idempotency, caller, () => Task.FromResult(ApiResult.Created(new { ok = true })));

        Assert.Equal(500, server5xx.Status);
        Assert.Equal(201, retried.Status);
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM idempotency_records WHERE state = 'complete'"));
    }

    private static async Task<ApiResult> RunAsync(
        Toolshed.Api.Infrastructure.Idempotency idempotency, Caller caller, Func<Task<ApiResult>> handler)
    {
        var (http, body) = await ContextAsync();
        return await idempotency.RunAsync(http, body, caller, (_, _) => handler());
    }

    private static async Task<(HttpContext Http, RequestBody Body)> ContextAsync()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/loans";
        context.Request.Headers["Idempotency-Key"] = "fragile";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{}"));
        return (context, await RequestBody.ReadAsync(context.Request));
    }
}
