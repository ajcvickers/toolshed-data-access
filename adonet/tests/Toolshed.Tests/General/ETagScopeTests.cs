using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.General;

/// <summary>ETAG-2/3: an ETag identifies one resource's state; another resource's ETag never matches.</summary>
public class ETagScopeTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task ETAG2_another_members_etag_is_412_and_ETAG3_does_not_give_304()
    {
        var (a, _) = await Api.CreateMemberAsync();
        var (b, _) = await Api.CreateMemberAsync();
        var etagA = await Api.ETagOfAsync($"/members/{a}");

        await Problem.AssertAsync(await Api.PatchAsync($"/members/{b}", ApiClient.AdminKey, new { displayName = "X" },
            headers: ApiClient.IfMatch(etagA)), 412, "precondition-failed");
        Assert.Equal(200, (int)(await Api.GetAsync($"/members/{b}", ApiClient.AdminKey,
            new Dictionary<string, string> { ["If-None-Match"] = etagA })).StatusCode);
    }

    [Fact]
    public async Task ETAG2_another_tools_etag_is_412_on_patch_and_delete()
    {
        var a = ApiClient.Id(await Api.CreateToolAsync());
        var b = ApiClient.Id(await Api.CreateToolAsync());
        var etagA = await Api.ETagOfAsync($"/tools/{a}");

        await Problem.AssertAsync(await Api.PatchAsync($"/tools/{b}", ApiClient.AdminKey, new { name = "X" },
            headers: ApiClient.IfMatch(etagA)), 412, "precondition-failed");
        await Problem.AssertAsync(await Api.DeleteAsync($"/tools/{b}", ApiClient.AdminKey, ApiClient.IfMatch(etagA)),
            412, "precondition-failed");
        Assert.Equal(200, (int)(await Api.GetAsync($"/tools/{b}", ApiClient.AdminKey,
            new Dictionary<string, string> { ["If-None-Match"] = etagA })).StatusCode);
    }
}
