using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Idempotency;

public class IdempotencyCoverageTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private static Dictionary<string, string> Key(string key) => new() { ["Idempotency-Key"] = key };

    private Task<HttpResponseMessage> PayAsync(string memberId, string key, long amount = 300) =>
        Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, new { amountCents = amount }, headers: Key(key));

    [Fact]
    public async Task IDEM3_a_different_body_while_the_first_is_in_progress_is_422_and_only_one_effect()
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => PayAsync(memberId, "mixed", i % 2 == 0 ? 300 : 301)));

        Assert.All(responses, r => Assert.Contains((int)r.StatusCode, new[] { 201, 409, 422 }));
        Assert.Contains(responses, r => (int)r.StatusCode == 422);
        Assert.Single(await EntriesAsync(memberId));
    }

    [Fact]
    public async Task IDEM5_the_key_expires_exactly_24_hours_after_arrival()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await PayAsync(memberId, "edge");
        var arrival = new DateTimeOffset(DateTime.SpecifyKind(
            (DateTime)(await CountAsync("SELECT created_at FROM idempotency_records"))!, DateTimeKind.Utc));

        await Api.SetClockAsync(arrival.AddHours(24).AddSeconds(-1));
        await Problem.AssertAsync(await PayAsync(memberId, "edge", 5), 422, "idempotency-key-reuse");

        await Api.SetClockAsync(arrival.AddHours(24));
        Assert.Equal(201, (int)(await PayAsync(memberId, "edge", 5)).StatusCode);
    }

    [Fact]
    public async Task IDEM2_a_404_is_stored_and_replayed()
    {
        var first = await PayAsync("nobody", "lost");
        var replay = await PayAsync("nobody", "lost");

        await Problem.AssertAsync(first, 404, "not-found");
        await Problem.AssertAsync(replay, 404, "not-found");
        await Problem.AssertAsync(await PayAsync("nobody", "lost", 7), 422, "idempotency-key-reuse");
    }

    [Fact]
    public async Task GEN8_invalid_key_does_not_hide_a_404()
    {
        var response = await Api.PostAsync("/members/nobody/payments", ApiClient.AdminKey, new { amountCents = 0 },
            headers: Key(new string('k', 101)));

        await Problem.AssertAsync(response, 404, "not-found");
    }

    [Fact]
    public async Task IDEM2_unicode_escapes_and_the_query_string_do_not_change_the_fingerprint()
    {
        var toolId = await ToolAsync();
        var (memberId, _) = await Api.CreateMemberAsync();
        var plain = $$"""{"toolId": "{{toolId}}", "memberId": "{{memberId}}", "dueDate": "{{Day(2)}}", "note": "é"}""";
        var escaped = $$"""{"toolId": "{{toolId}}", "memberId": "{{memberId}}", "dueDate": "{{Day(2)}}", "note": "é"}""";

        var first = await Api.PostAsync("/loans", ApiClient.AdminKey, rawBody: plain, headers: Key("uni"));
        var replay = await Api.PostAsync("/loans?x=1", ApiClient.AdminKey, rawBody: escaped, headers: Key("uni"));

        Assert.Equal(201, (int)replay.StatusCode);
        Assert.Equal(first.Headers.Location, replay.Headers.Location);
        Assert.Single(await AllAsync("/loans"));
    }

    [Fact]
    public async Task IDEM2_empty_body_and_empty_object_are_different_requests()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        await Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, rawBody: "", headers: Key("empty"));

        await Problem.AssertAsync(await Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, rawBody: "{}", headers: Key("empty")),
            422, "idempotency-key-reuse");
    }
}
