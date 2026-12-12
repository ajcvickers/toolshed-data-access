using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

/// <summary>TOOL-2, GEN-17: asset-tag uniqueness under concurrency; losers get 4xx, never 500.</summary>
public class AssetTagRaceTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private const int Rounds = 10;

    [Fact]
    public async Task TOOL6_concurrent_imports_of_the_same_tags_in_opposite_orders_never_500()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var tags = Enumerable.Range(0, 50).Select(i => $"IMP-{round:D2}{i:D2}").ToArray();
            var forward = new { tools = tags.Select(t => ApiClient.ToolBody(new { assetTag = t })).ToArray() };
            var backward = new { tools = tags.Reverse().Select(t => ApiClient.ToolBody(new { assetTag = t })).ToArray() };

            var responses = await Task.WhenAll(
                Api.PostAsync("/tools/import", ApiClient.AdminKey, forward),
                Api.PostAsync("/tools/import", ApiClient.AdminKey, backward));

            Assert.Single(responses, r => (int)r.StatusCode == 201);
            Assert.Single(responses, r => (int)r.StatusCode is 400 or 409);
        }
    }

    [Fact]
    public async Task TOOL6_import_racing_a_create_of_the_same_tag_one_wins()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var tag = $"RCE-{round:D4}";
            var responses = await Task.WhenAll(
                Api.PostAsync("/tools/import", ApiClient.AdminKey, new { tools = new[] { ApiClient.ToolBody(new { assetTag = tag }) } }),
                Api.PostAsync("/tools", ApiClient.AdminKey, ApiClient.ToolBody(new { assetTag = tag })));

            Assert.Single(responses, r => (int)r.StatusCode == 201);
            Assert.Single(responses, r => (int)r.StatusCode is 400 or 409);
        }
    }

    [Fact]
    public async Task TOOL4_concurrent_patches_swapping_two_tags_both_get_409_never_500()
    {
        for (var round = 0; round < Rounds * 2; round++)
        {
            var a = await Api.CreateToolAsync(new { assetTag = $"SWA-{round:D4}" });
            var b = await Api.CreateToolAsync(new { assetTag = $"SWB-{round:D4}" });
            var (idA, idB) = (ApiClient.Id(a), ApiClient.Id(b));

            var responses = await Task.WhenAll(
                Api.PatchAsync($"/tools/{idA}", ApiClient.AdminKey, new { assetTag = $"SWB-{round:D4}" },
                    headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{idA}"))),
                Api.PatchAsync($"/tools/{idB}", ApiClient.AdminKey, new { assetTag = $"SWA-{round:D4}" },
                    headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{idB}"))));

            foreach (var r in responses) await Problem.AssertAsync(r, 409, "duplicate-asset-tag");
        }
    }

    [Fact]
    public async Task TOOL2_concurrent_patches_to_the_same_new_tag_one_wins()
    {
        var a = ApiClient.Id(await Api.CreateToolAsync());
        var b = ApiClient.Id(await Api.CreateToolAsync());

        var responses = await Task.WhenAll(
            Api.PatchAsync($"/tools/{a}", ApiClient.AdminKey, new { assetTag = "NEW-0001" }, headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{a}"))),
            Api.PatchAsync($"/tools/{b}", ApiClient.AdminKey, new { assetTag = "new-0001" }, headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{b}"))));

        Assert.Single(responses, r => (int)r.StatusCode == 200);
        await Problem.AssertAsync(responses.Single(r => (int)r.StatusCode != 200), 409, "duplicate-asset-tag");
    }
}
