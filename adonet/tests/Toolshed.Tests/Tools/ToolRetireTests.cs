using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

public class ToolRetireTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task TOOL5_retire_is_204_and_idempotent_but_needs_current_if_match()
    {
        var id = (await Api.CreateToolAsync()).GetProperty("id").GetString();
        var etag = await Api.ETagOfAsync($"/tools/{id}");

        await ApiClient.ExpectAsync(await Api.DeleteAsync($"/tools/{id}", ApiClient.AdminKey, ApiClient.IfMatch(etag)), 204);

        var retired = await Api.GetAsync($"/tools/{id}", ApiClient.AdminKey);
        Assert.True((await ApiClient.JsonAsync(retired)).GetProperty("retired").GetBoolean());
        var newETag = retired.Headers.ETag!.ToString();
        Assert.NotEqual(etag, newETag);

        await Problem.AssertAsync(await Api.DeleteAsync($"/tools/{id}", ApiClient.AdminKey, ApiClient.IfMatch(etag)), 412, "precondition-failed");
        await Problem.AssertAsync(await Api.DeleteAsync($"/tools/{id}", ApiClient.AdminKey), 428, "precondition-required");
        await ApiClient.ExpectAsync(await Api.DeleteAsync($"/tools/{id}", ApiClient.AdminKey, ApiClient.IfMatch(newETag)), 204);
        Assert.Equal(newETag, await Api.ETagOfAsync($"/tools/{id}"));
    }

    [Fact]
    public async Task TOOL5_member_delete_of_missing_tool_is_404_of_existing_is_403()
    {
        var id = (await Api.CreateToolAsync()).GetProperty("id").GetString();
        var (_, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.DeleteAsync("/tools/missing", key), 404, "not-found");
        await Problem.AssertAsync(await Api.DeleteAsync($"/tools/{id}", key), 403, "forbidden");
    }

    [Fact]
    public async Task GEN1_delete_ignores_body()
    {
        var id = (await Api.CreateToolAsync()).GetProperty("id").GetString();
        var etag = await Api.ETagOfAsync($"/tools/{id}");

        var response = await Api.SendAsync(HttpMethod.Delete, $"/tools/{id}", ApiClient.AdminKey,
            rawBody: "not json", headers: ApiClient.IfMatch(etag), contentType: "text/plain");

        Assert.Equal(204, (int)response.StatusCode);
    }
}
