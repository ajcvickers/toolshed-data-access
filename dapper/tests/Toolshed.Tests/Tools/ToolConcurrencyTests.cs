using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

/// <summary>GEN-17 races for tools: TOOL-2 asset-tag uniqueness and ETAG-4.</summary>
public class ToolConcurrencyTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task Asset_tag_burst_creates_exactly_one()
    {
        var tag = TestTools.NewAssetTag();
        var client = app.Admin();

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => client.PostAsJsonAsync("/tools", new
        {
            assetTag = i % 2 == 0 ? tag : tag.ToLowerInvariant(),
            name = $"Burst {i}",
            category = "garden",
            dailyFeeCents = 100,
            depositCents = 100,
        })));

        Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            await response.ShouldBeProblemAsync(409, "duplicate-asset-tag");
        }
    }

    [Fact]
    public async Task Same_if_match_patch_burst_has_one_winner()
    {
        var tool = await app.CreateToolAsync();
        var client = app.Admin();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            client.PatchJsonAsync($"/tools/{tool.Id}", $$"""{"dailyFeeCents":{{i + 1}}}""", tool.ETag)));

        Assert.Single(responses, r => (int)r.StatusCode == 200);
        foreach (var response in responses.Where(r => (int)r.StatusCode != 200))
        {
            await response.ShouldBeProblemAsync(412, "precondition-failed");
        }
    }

    [Fact]
    public async Task Creates_and_patches_racing_for_one_tag_have_one_winner()
    {
        var tag = TestTools.NewAssetTag();
        var others = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => app.CreateToolAsync()));
        var client = app.Admin();

        var creates = Enumerable.Range(0, 10).Select(i => client.PostAsJsonAsync("/tools", new
        {
            assetTag = tag, name = $"Racer {i}", category = "other", dailyFeeCents = 1, depositCents = 1,
        }));
        var patches = others.Select(t => client.PatchJsonAsync($"/tools/{t.Id}", $$"""{"assetTag":"{{tag.ToLowerInvariant()}}"}""", t.ETag));
        var responses = await Task.WhenAll(creates.Concat(patches));

        Assert.Single(responses, r => (int)r.StatusCode is 200 or 201);
        foreach (var response in responses.Where(r => (int)r.StatusCode is not (200 or 201)))
        {
            await response.ShouldBeProblemAsync(409, "duplicate-asset-tag");
        }
    }

    [Fact]
    public async Task Imports_sharing_tags_in_crossed_order_never_fail_with_500()
    {
        for (var round = 0; round < 5; round++)
        {
            var tags = Enumerable.Range(0, 4).Select(_ => TestTools.NewAssetTag()).ToArray();
            string Import(IEnumerable<string> order) => $$"""{"tools":[{{string.Join(",", order.Select(tag =>
                $$$"""{"assetTag":"{{{tag}}}","name":"Crossed","category":"other","dailyFeeCents":1,"depositCents":1}"""))}}]}""";
            var client = app.Admin();

            var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
                client.SendJsonAsync(HttpMethod.Post, "/tools/import", Import(i % 2 == 0 ? tags : tags.Reverse()))));

            Assert.Single(responses, r => (int)r.StatusCode == 201);
            Assert.All(responses, r => Assert.Contains((int)r.StatusCode, new[] { 201, 400, 409 }));
        }
    }
}
