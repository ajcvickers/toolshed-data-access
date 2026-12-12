using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class RoleTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task AUTH6_member_role_gets_403_on_every_staff_endpoint()
    {
        var tool = await Api.CreateToolAsync();
        var toolId = ApiClient.Id(tool);
        var etag = ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}"));
        var (_, key) = await Api.CreateMemberAsync();

        var responses = new[]
        {
            await Api.GetAsync("/members", key),
            await Api.PostAsync("/members", key, new { email = ApiClient.UniqueEmail(), displayName = "X" }),
            await Api.PostAsync("/tools", key, ApiClient.ToolBody()),
            await Api.PostAsync("/tools/import", key, new { tools = new[] { ApiClient.ToolBody() } }),
            await Api.PatchAsync($"/tools/{toolId}", key, new { name = "X" }, headers: etag),
            await Api.DeleteAsync($"/tools/{toolId}", key, etag),
            await Api.PostAsync("/loans", key, new { reservationId = (string?)null }),
            await Api.GetAsync("/reports/utilization?from=2030-01-01&to=2030-01-02", key),
            await Api.GetAsync("/reports/overdue", key),
        };

        foreach (var response in responses) await Problem.AssertAsync(response, 403, "forbidden");
    }

    [Fact]
    public async Task AUTH3_each_role_can_do_what_the_role_before_it_can()
    {
        var (_, staffKey) = await Api.CreateMemberAsync("staff");

        // Staff can use member endpoints; admin can use staff endpoints.
        await ApiClient.ExpectAsync(await Api.GetAsync("/tools", staffKey), 200);
        await ApiClient.ExpectAsync(await Api.PostAsync("/tools", staffKey, ApiClient.ToolBody()), 201);
        await ApiClient.ExpectAsync(await Api.GetAsync("/members", ApiClient.AdminKey), 200);
        await ApiClient.ExpectAsync(await Api.GetAsync("/reports/overdue", ApiClient.AdminKey), 200);
        await Problem.AssertAsync(await Api.PostAsync("/members", staffKey, new { email = ApiClient.UniqueEmail(), displayName = "X" }), 403, "forbidden");
    }
}
