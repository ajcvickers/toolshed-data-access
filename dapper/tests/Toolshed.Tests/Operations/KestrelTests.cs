using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Operations;

/// <summary>Behavior that only shows on real Kestrel: GEN-3 dot-segment IDs and the 5 MiB body floor.</summary>
public class KestrelTests(KestrelApp app) : IClassFixture<KestrelApp>
{
    private static void AssertNotFound(int status, string body)
    {
        Assert.True(status == 404, $"Expected 404 but got {status}: {body}");
        Assert.Equal(ApiAssertions.ProblemTypeBase + "not-found", JsonDocument.Parse(body).RootElement.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("/members/.")]
    [InlineData("/members/..")]
    [InlineData("/tools/.")]
    [InlineData("/tools/%2E")]
    [InlineData("/tools/.?view=x")]
    [InlineData("/reservations/.")]
    [InlineData("/loans/.")]
    [InlineData("/members/./statement")]
    public async Task A_dot_segment_id_is_not_found(string target)
    {
        var (status, body) = await app.SendRawAsync("GET", target);

        AssertNotFound(status, body);
    }

    [Theory]
    [InlineData("/reservations/./cancel")]
    [InlineData("/loans/../return")]
    [InlineData("/ledger-entries/./waive")]
    [InlineData("/members/./api-key")]
    public async Task A_dot_segment_id_in_an_action_is_not_found(string target)
    {
        var (status, body) = await app.SendRawAsync("POST", target);

        AssertNotFound(status, body);
    }

    [Fact]
    public async Task Authentication_comes_before_a_dot_segment_404()
    {
        var (status, _) = await app.SendRawAsync("GET", "/members/.", apiKey: null);

        Assert.Equal(401, status);
    }

    [Fact]
    public async Task Ordinary_targets_still_work_over_kestrel()
    {
        var member = await app.CreateMemberAsync();

        Assert.Equal(200, (await app.SendRawAsync("GET", "/members")).Status);
        Assert.Equal(200, (await app.SendRawAsync("GET", "/members?limit=1")).Status);
        Assert.Equal(200, (await app.SendRawAsync("GET", $"/members/{member.Id}")).Status);
        Assert.Equal(200, (await app.SendRawAsync("GET", "/health", apiKey: null)).Status);
    }

    [Fact]
    public async Task A_5_MiB_body_is_accepted()
    {
        var padding = new string('x', 5 * 1024 * 1024);
        var body = new { assetTag = TestTools.NewAssetTag(), name = "Big body", category = "other", dailyFeeCents = 0, depositCents = 0, padding };

        var response = await app.KestrelClient(ToolshedApp.AdminKey).PostAsJsonAsync("/tools", body);

        Assert.True(201 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_body_over_6_MiB_is_rejected_as_a_validation_error()
    {
        var padding = new string('x', 7 * 1024 * 1024);
        var body = new { assetTag = TestTools.NewAssetTag(), name = "Too big", category = "other", dailyFeeCents = 0, depositCents = 0, padding };

        var response = await app.KestrelClient(ToolshedApp.AdminKey).PostAsJsonAsync("/tools", body);

        await response.ShouldBeProblemAsync(400, "validation");
    }

    [Fact]
    public async Task The_query_string_is_not_part_of_an_idempotency_fingerprint()
    {
        // IDEM-2. Only Kestrel passes the raw target, query included, to the server.
        var staff = await app.CreateMemberAsync("staff");
        var member = await app.CreateMemberAsync();
        var client = app.KestrelClient(staff.ApiKey);
        var path = $"/members/{member.Id}/payments";

        var first = await client.PostKeyedAsync(path, """{"amountCents":100}""", "pay-query");
        var second = await client.PostKeyedAsync(path + "?note=again", """{"amountCents":100}""", "pay-query");

        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(201, (int)second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(-100, await app.BalanceOfAsync(member.Id));
    }
}
