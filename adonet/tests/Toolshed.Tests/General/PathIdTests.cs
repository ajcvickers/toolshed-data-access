using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.General;

public class PathIdTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    public static TheoryData<string> OddIds() => new()
    {
        new string('a', 1900),
        "a%2Fb",
        "a%20b",
        "%C3%A9t%C3%A9",
        "x'; DROP TABLE members; --".Replace("'", "%27").Replace(" ", "%20").Replace(";", "%3B"),
        "~._-",
    };

    [Theory]
    [MemberData(nameof(OddIds))]
    public async Task GEN3_odd_member_ids_are_404(string id) =>
        await Problem.AssertAsync(await Api.GetAsync($"/members/{id}", ApiClient.AdminKey), 404, "not-found");

    [Theory]
    [MemberData(nameof(OddIds))]
    public async Task GEN3_odd_tool_ids_are_404(string id) =>
        await Problem.AssertAsync(await Api.GetAsync($"/tools/{id}", ApiClient.AdminKey), 404, "not-found");

    [Theory]
    [MemberData(nameof(OddIds))]
    public async Task GEN3_odd_reservation_ids_are_404(string id) =>
        await Problem.AssertAsync(await Api.GetAsync($"/reservations/{id}", ApiClient.AdminKey), 404, "not-found");

    [Theory]
    [MemberData(nameof(OddIds))]
    public async Task GEN3_odd_loan_ids_are_404(string id) =>
        await Problem.AssertAsync(await Api.GetAsync($"/loans/{id}", ApiClient.AdminKey), 404, "not-found");
}
