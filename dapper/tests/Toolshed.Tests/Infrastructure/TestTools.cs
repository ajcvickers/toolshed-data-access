using System.Net.Http.Json;

namespace Toolshed.Tests.Infrastructure;

/// <summary>A tool created through the API.</summary>
public sealed record TestTool(string Id, string AssetTag, string ETag);

public static class TestTools
{
    /// <summary>A random valid asset tag (TOOL-2), upper-case.</summary>
    public static string NewAssetTag() =>
        new string(Enumerable.Range(0, 4).Select(_ => (char)('A' + Random.Shared.Next(26))).ToArray())
        + "-" + Random.Shared.Next(0, 1_000_000).ToString("D6");

    /// <summary>Creates a tool as the admin (TOOL-1).</summary>
    public static async Task<TestTool> CreateToolAsync(
        this ToolshedApp app,
        string? assetTag = null,
        string name = "Cordless drill",
        string category = "power-tools",
        long dailyFeeCents = 300,
        long depositCents = 5000,
        string? condition = null,
        string[]? tags = null,
        string? description = null)
    {
        assetTag ??= NewAssetTag();
        var response = await app.Admin().PostAsJsonAsync("/tools",
            new { assetTag, name, category, dailyFeeCents, depositCents, condition, tags, description });
        Assert.True(201 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        return new TestTool(body.GetProperty("id").GetString()!, body.GetProperty("assetTag").GetString()!, response.Headers.ETag!.Tag);
    }

    /// <summary>Applies a merge patch to a tool as the admin, with its current ETag (TOOL-4).</summary>
    public static async Task PatchToolAsync(this ToolshedApp app, string toolId, string json)
    {
        var etag = (await app.Admin().GetAsync($"/tools/{toolId}")).Headers.ETag!.Tag;
        var response = await app.Admin().PatchJsonAsync($"/tools/{toolId}", json, etag);
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
