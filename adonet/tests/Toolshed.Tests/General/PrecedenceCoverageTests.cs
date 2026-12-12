using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.General;

public class PrecedenceCoverageTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    [Fact]
    public async Task AUTH4_suspended_staff_gets_member_suspended_on_every_staff_mutation()
    {
        var (loanId, toolId, memberId) = await NewLoanAsync(days: 1);
        var (activeLoan, _, _) = await NewLoanAsync(days: 10);
        await MoveClockAsync("2030-03-05T09:00:00Z");
        await ReturnAsync(loanId);
        var lateId = await EntryIdAsync(memberId, "late-fee");
        var (staffId, key) = await Api.CreateMemberAsync("staff");
        await Api.SuspendAsync(staffId);
        var tool = ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}"));

        var responses = new[]
        {
            await Api.DeleteAsync($"/tools/{toolId}", key, tool),
            await Api.PatchAsync($"/tools/{toolId}", key, new { name = "X" }, headers: tool),
            await Api.PostAsync("/tools", key, ApiClient.ToolBody()),
            await Api.PostAsync("/tools/import", key, new { tools = new[] { ApiClient.ToolBody() } }),
            await Api.PostAsync($"/loans/{activeLoan}/return", key, new { condition = "good" }),
            await Api.PostAsync("/loans", key, new { toolId, memberId, dueDate = Day(6) }),
            await Api.PostAsync($"/members/{memberId}/payments", key, new { amountCents = 1 }),
            await Api.PostAsync($"/ledger-entries/{lateId}/waive", key),
            await Api.PostAsync("/reservations", key, new { toolId, startDate = Day(6), endDate = Day(7) }),
        };

        foreach (var response in responses) await Problem.AssertAsync(response, 403, "member-suspended");
    }

    public static TheoryData<string, string> OddIdRoutes() => new()
    {
        { "PATCH", "/members/{0}" }, { "POST", "/members/{0}/api-key" }, { "GET", "/members/{0}/statement?from=2030-03-01&to=2030-03-02" },
        { "POST", "/members/{0}/payments" }, { "PATCH", "/tools/{0}" }, { "DELETE", "/tools/{0}" },
        { "GET", "/tools/{0}/availability?from=2030-03-01&to=2030-03-02" }, { "POST", "/reservations/{0}/cancel" },
        { "POST", "/loans/{0}/return" }, { "POST", "/ledger-entries/{0}/waive" },
    };

    [Theory]
    [MemberData(nameof(OddIdRoutes))]
    public async Task GEN3_odd_ids_on_every_route_with_a_path_id_are_404(string method, string template)
    {
        foreach (var id in new[] { new string('z', 1900), "a%2Fb", "a%20b", "%C3%A9t%C3%A9", "~._-" })
        {
            var response = await Api.SendAsync(new HttpMethod(method), string.Format(template, id), ApiClient.AdminKey,
                rawBody: "{}", headers: ApiClient.IfMatch("\"x\""));
            await Problem.AssertAsync(response, 404, "not-found");
        }
    }

    [Fact]
    public async Task GEN1_bodyless_endpoints_ignore_any_body_and_content_type()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        var garbage = new Func<string, Task<HttpResponseMessage>>(path =>
            Api.SendAsync(HttpMethod.Post, path, ApiClient.AdminKey, rawBody: "<not json>", contentType: "text/plain"));

        Assert.Equal(200, (int)(await garbage($"/members/{memberId}/api-key")).StatusCode);
        Assert.Equal(204, (int)(await Api.SendAsync(HttpMethod.Delete, "/_test/clock", rawBody: "x", contentType: "text/plain")).StatusCode);
        Assert.Equal(204, (int)(await Api.SendAsync(HttpMethod.Post, "/_test/reset", rawBody: "x", contentType: "text/plain")).StatusCode);
    }
}
