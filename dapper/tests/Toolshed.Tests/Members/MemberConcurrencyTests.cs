using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

/// <summary>GEN-17 races for members: MEM-1 email uniqueness and ETAG-4.</summary>
public class MemberConcurrencyTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task Email_burst_creates_exactly_one()
    {
        var email = $"burst-{Guid.NewGuid():N}@example.com";
        var client = app.Admin();

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            client.PostAsJsonAsync("/members", new
            {
                email = i % 2 == 0 ? email : email.ToUpperInvariant(),
                displayName = $"Burst {i}",
            })));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            await response.ShouldBeProblemAsync(409, "duplicate-email");
        }
    }

    [Fact]
    public async Task Same_if_match_patch_burst_has_one_winner()
    {
        var member = await app.CreateMemberAsync();
        var client = app.Admin();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            client.PatchJsonAsync($"/members/{member.Id}", $$"""{"displayName":"Racer {{i}}"}""", member.ETag)));

        Assert.Single(responses, r => (int)r.StatusCode == 200);
        foreach (var response in responses.Where(r => (int)r.StatusCode != 200))
        {
            await response.ShouldBeProblemAsync(412, "precondition-failed");
        }
    }
}
