using Microsoft.Extensions.DependencyInjection;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Idempotency;

/// <summary>Expired idempotency records are deleted, so the table does not grow without bound.</summary>
public class IdempotencyRetentionTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private Toolshed.Api.Infrastructure.Idempotency Idempotency =>
        Fixture.Services.GetRequiredService<Toolshed.Api.Infrastructure.Idempotency>();

    private async Task<long> RecordCountAsync() => (long)(await Fixture.ScalarAsync("SELECT count(*) FROM idempotency_records"))!;

    [Fact]
    public async Task IDEM5_purge_deletes_records_from_the_moment_they_expire_and_keeps_live_ones()
    {
        await StartAtAsync("2030-03-01T09:00:00Z");
        var (memberId, _) = await Api.CreateMemberAsync();
        var key = new Dictionary<string, string> { ["Idempotency-Key"] = "kept-then-purged" };
        await ApiClient.ExpectAsync(await Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey,
            new { amountCents = 100 }, headers: key), 201);

        var arrival = (DateTime)(await Fixture.ScalarAsync("SELECT created_at FROM idempotency_records"))!;
        var expiry = new DateTimeOffset(arrival, TimeSpan.Zero).AddHours(24);

        await Api.SetClockAsync(expiry.AddSeconds(-5));
        await Idempotency.PurgeExpiredAsync(CancellationToken.None);
        Assert.Equal(1L, await RecordCountAsync());

        await Api.SetClockAsync(expiry);
        await Idempotency.PurgeExpiredAsync(CancellationToken.None);
        Assert.Equal(0L, await RecordCountAsync());
    }

    [Fact]
    public async Task OPS_purge_runs_in_the_background_after_startup()
    {
        await StartAtAsync("2030-03-01T09:00:00Z");
        await Fixture.ExecAsync("""
            INSERT INTO idempotency_records (member_id, key, fingerprint, created_at, state)
            VALUES ('someone', 'old', 'f', '2030-02-01T00:00:00Z', 'complete')
            """);

        await Fixture.RestartAsync();

        for (var i = 0; i < 50 && await RecordCountAsync() > 0; i++) await Task.Delay(100);
        Assert.Equal(0L, await RecordCountAsync());
    }
}
