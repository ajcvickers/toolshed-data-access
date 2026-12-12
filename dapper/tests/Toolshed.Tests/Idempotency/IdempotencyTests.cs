using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;
using Toolshed.Infrastructure.Database;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Idempotency;

/// <summary>IDEM-1..3 and IDEM-5 on POST /loans (LOAN-3) and POST /members/{id}/payments (LED-4). Today is 2030-03-01.</summary>
public class IdempotencyTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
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

    private string PaymentsPath => $"/members/{_member.Id}/payments";

    private Task<HttpResponseMessage> PayAsync(string key, long amountCents = 100, TestMember? caller = null) =>
        app.As(caller ?? _staff).PostKeyedAsync(PaymentsPath, $$"""{"amountCents":{{amountCents}}}""", key);

    private static async Task AssertSameResponseAsync(HttpResponseMessage first, HttpResponseMessage second)
    {
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Equal(first.Content.Headers.ContentType?.MediaType, second.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_repeated_keyed_payment_is_replayed_and_posted_once()
    {
        var first = await PayAsync("pay-1");
        var second = await PayAsync("pay-1");

        Assert.Equal(201, (int)first.StatusCode);
        await AssertSameResponseAsync(first, second);
        Assert.Equal(-100, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_repeated_keyed_checkout_returns_the_same_loan_and_location()
    {
        var tool = await app.CreateToolAsync();
        var json = $$"""{"toolId":"{{tool.Id}}","memberId":"{{_member.Id}}","dueDate":"2030-03-03"}""";

        var first = await app.As(_staff).PostKeyedAsync("/loans", json, "loan-1");
        var second = await app.As(_staff).PostKeyedAsync("/loans", json, "loan-1");

        Assert.Equal(201, (int)first.StatusCode);
        Assert.NotNull(first.Headers.Location);
        await AssertSameResponseAsync(first, second);
        var loans = await (await app.Admin().GetAsync($"/loans?toolId={tool.Id}")).ReadJsonAsync();
        Assert.Equal(1, loans.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Equivalent_bodies_are_the_same_request()
    {
        var first = await app.As(_staff).PostKeyedAsync(PaymentsPath, """{"amountCents":100,"x":[1,2]}""", "pay-eq");
        var second = await app.As(_staff).PostKeyedAsync(PaymentsPath, """ { "x" : [1, 2.0], "amountCents" : 100.0 } """, "pay-eq");

        await AssertSameResponseAsync(first, second);
        Assert.Equal(-100, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_business_rule_error_is_replayed_after_its_cause_is_gone()
    {
        var tool = await app.CreateToolAsync(condition: "broken");
        var json = $$"""{"toolId":"{{tool.Id}}","memberId":"{{_member.Id}}","dueDate":"2030-03-03"}""";
        var first = await app.As(_staff).PostKeyedAsync("/loans", json, "loan-broken");
        await first.ShouldBeProblemAsync(409, "tool-unavailable");
        await app.Admin().PatchJsonAsync($"/tools/{tool.Id}", """{"condition":"good"}""", tool.ETag);

        var second = await app.As(_staff).PostKeyedAsync("/loans", json, "loan-broken");

        await AssertSameResponseAsync(first, second);
        Assert.Equal("application/problem+json", second.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Validation_errors_and_404s_are_replayed()
    {
        var invalid = await PayAsync("pay-invalid", amountCents: 0);
        var unknown = await app.As(_staff).PostKeyedAsync("/members/nope/payments", """{"amountCents":5}""", "pay-404");

        await AssertSameResponseAsync(invalid, await PayAsync("pay-invalid", amountCents: 0));
        await AssertSameResponseAsync(unknown, await app.As(_staff).PostKeyedAsync("/members/nope/payments", """{"amountCents":5}""", "pay-404"));
    }

    [Fact]
    public async Task The_same_key_with_another_body_is_reuse()
    {
        await PayAsync("pay-reuse", 100);

        var response = await PayAsync("pay-reuse", 200);

        await response.ShouldBeProblemAsync(422, "idempotency-key-reuse");
        Assert.Equal(-100, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task The_same_key_on_another_path_is_reuse()
    {
        var other = await app.CreateMemberAsync();
        await PayAsync("pay-path");

        var response = await app.As(_staff).PostKeyedAsync($"/members/{other.Id}/payments", """{"amountCents":100}""", "pay-path");

        await response.ShouldBeProblemAsync(422, "idempotency-key-reuse");
    }

    [Fact]
    public async Task Keys_belong_to_the_caller()
    {
        var otherStaff = await app.CreateMemberAsync("staff");
        await PayAsync("pay-shared");

        var response = await PayAsync("pay-shared", caller: otherStaff);

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(-200, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task Requests_without_a_key_are_processed_each_time()
    {
        await app.As(_staff).PostAsJsonAsync(PaymentsPath, new { amountCents = 100 });
        await app.As(_staff).PostAsJsonAsync(PaymentsPath, new { amountCents = 100 });

        Assert.Equal(-200, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task The_header_is_ignored_on_other_endpoints()
    {
        var tool = await app.CreateToolAsync();
        var json = $$"""{"toolId":"{{tool.Id}}","startDate":"2030-03-05","endDate":"2030-03-06"}""";

        var response = await app.As(_member).PostKeyedAsync("/reservations", json, "not a valid key");

        Assert.Equal(201, (int)response.StatusCode);
    }

    public static TheoryData<string> InvalidKeys() =>
    [
        new string('k', 101),
        "has space",
        "del" + (char)0x7F,
    ];

    [Theory]
    [MemberData(nameof(InvalidKeys))]
    public async Task An_invalid_key_is_a_validation_error(string key)
    {
        var response = await PayAsync(key);

        await CreateMemberTests.AssertValidationKeysAsync(response, ["Idempotency-Key"]);
        Assert.Equal(0, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task An_invalid_key_is_reported_with_body_errors()
    {
        var payment = await PayAsync("has space", amountCents: 0);
        var loan = await app.As(_staff).PostKeyedAsync("/loans", "{}", "has space");

        await CreateMemberTests.AssertValidationKeysAsync(payment, ["Idempotency-Key", "amountCents"]);
        await CreateMemberTests.AssertValidationKeysAsync(loan, ["Idempotency-Key", "toolId", "memberId", "dueDate"]);
    }

    [Fact]
    public async Task Keys_of_1_to_100_printable_ascii_characters_are_accepted()
    {
        var longest = new string(Enumerable.Range(0, 100).Select(i => (char)(0x21 + i % 94)).ToArray());

        Assert.Equal(201, (int)(await PayAsync(longest)).StatusCode);
        Assert.Equal(201, (int)(await PayAsync("~")).StatusCode);
    }

    [Fact]
    public async Task A_replay_comes_before_suspension()
    {
        var staff = await app.CreateMemberAsync("staff");
        var first = await PayAsync("pay-suspended", caller: staff);
        await app.SetStatusAsync(staff.Id, "suspended");

        var second = await PayAsync("pay-suspended", caller: staff);

        await AssertSameResponseAsync(first, second);
    }

    [Fact]
    public async Task A_key_expires_24_hours_after_its_request_arrived()
    {
        var arrival = new DateTime(2030, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        await app.SetClockAsync(arrival);
        var first = await PayAsync("pay-expiry");

        await app.SetClockAsync(arrival.AddHours(24).AddSeconds(-1));
        await AssertSameResponseAsync(first, await PayAsync("pay-expiry"));
        Assert.Equal(-100, await app.BalanceOfAsync(_member.Id));

        await app.SetClockAsync(arrival.AddHours(24));
        var renewed = await PayAsync("pay-expiry");
        Assert.Equal(201, (int)renewed.StatusCode);
        Assert.Equal(-200, await app.BalanceOfAsync(_member.Id));
        Assert.Equal(renewed.StatusCode, (await PayAsync("pay-expiry")).StatusCode); // the renewed key replays
        Assert.Equal(-200, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_5xx_response_is_not_stored()
    {
        // A trigger makes the payment of 4242 fail inside the handler, so the server answers 500.
        await using var connection = new NpgsqlConnection(DatabaseUrl.ToConnectionString(app.Database.Url));
        await connection.OpenAsync();
        await connection.ExecuteAsync("""
            create function fail_4242() returns trigger language plpgsql as $$
            begin if new.amount_cents = -4242 then raise exception 'injected failure'; end if; return new; end $$;
            create trigger fail_4242 before insert on ledger_entries for each row execute function fail_4242();
            """);
        try
        {
            Assert.Equal(500, (int)(await PayAsync("pay-500", 4242)).StatusCode);
            Assert.Equal(500, (int)(await PayAsync("pay-500", 4242)).StatusCode);
        }
        finally
        {
            await connection.ExecuteAsync("drop trigger fail_4242 on ledger_entries; drop function fail_4242();");
        }

        var retried = await PayAsync("pay-500", 4242);

        Assert.Equal(201, (int)retried.StatusCode);
        Assert.Equal(-4242, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task An_invalid_key_is_reported_with_an_unknown_reservation()
    {
        var response = await app.As(_staff).PostKeyedAsync("/loans", """{"reservationId":"nope"}""", "has space");

        await CreateMemberTests.AssertValidationKeysAsync(response, ["Idempotency-Key", "reservationId"]);
    }

    [Fact]
    public async Task A_request_the_client_abandoned_still_stores_its_real_response()
    {
        // Hold the member row so the payment's insert waits (its foreign key needs a share lock on it).
        await using var holder = new Npgsql.NpgsqlConnection(Toolshed.Infrastructure.Database.DatabaseUrl.ToConnectionString(app.Database.Url));
        await holder.OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await using (var lockMember = new Npgsql.NpgsqlCommand("select 1 from members where id = @id for update", holder, transaction))
        {
            lockMember.Parameters.AddWithValue("id", _member.Id);
            await lockMember.ExecuteNonQueryAsync();
        }
        using var abandon = new CancellationTokenSource();
        var request = new HttpRequestMessage(HttpMethod.Post, PaymentsPath)
        {
            Content = new StringContent("""{"amountCents":100}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", "abandoned");
        var pending = app.As(_staff).SendAsync(request, abandon.Token);
        await Task.Delay(500);
        abandon.Cancel();
        await Task.Delay(300);
        await transaction.CommitAsync(); // the payment now commits on the server, after the client has gone
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);

        HttpResponseMessage retry;
        var attempts = 0;
        do
        {
            retry = await PayAsync("abandoned");
            if ((int)retry.StatusCode != 409) break;
            await Task.Delay(100);
        } while (++attempts < 50);

        Assert.Equal(201, (int)retry.StatusCode);
        Assert.Equal(-100, (await retry.ReadJsonAsync()).GetProperty("amountCents").GetInt64());
        Assert.Equal(-100, await app.BalanceOfAsync(_member.Id));
    }
}
