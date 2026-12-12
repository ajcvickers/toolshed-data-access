using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

public class LoanReadTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private async Task<string[]> ListIdsAsync(string query, string key = ApiClient.AdminKey, int limit = 100)
    {
        var ids = new List<string>();
        string? cursor = null;
        do
        {
            var page = await Api.GetJsonAsync($"/loans?{query}&limit={limit}" + (cursor is null ? "" : $"&cursor={cursor}"), key);
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(ApiClient.Id));
            var next = page.GetProperty("nextCursor");
            cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
        } while (cursor is not null);
        return ids.ToArray();
    }

    [Fact]
    public async Task LOAN5_owner_or_staff_can_read()
    {
        var (memberId, memberKey) = await Api.CreateMemberAsync();
        var (_, otherKey) = await Api.CreateMemberAsync();
        var (loanId, _, _) = await NewLoanAsync(memberId: memberId);

        Assert.Equal(loanId, ApiClient.Id(await Api.GetJsonAsync($"/loans/{loanId}", memberKey)));
        await Problem.AssertAsync(await Api.GetAsync($"/loans/{loanId}", otherKey), 404, "not-found");
    }

    [Fact]
    public async Task LOAN5_embedded_summaries_show_current_values()
    {
        var (loanId, toolId, memberId) = await NewLoanAsync();
        await Api.PatchAsync($"/tools/{toolId}", ApiClient.AdminKey, new { name = "Renamed" },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/tools/{toolId}")));
        await Api.PatchAsync($"/members/{memberId}", ApiClient.AdminKey, new { displayName = "Robin" },
            headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/members/{memberId}")));

        var loan = await Api.GetJsonAsync($"/loans/{loanId}");

        Assert.Equal("Renamed", loan.GetProperty("tool").GetProperty("name").GetString());
        Assert.Equal("Robin", loan.GetProperty("member").GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task LOAN6_member_sees_only_own_loans()
    {
        var (memberId, memberKey) = await Api.CreateMemberAsync();
        var (mine, _, _) = await NewLoanAsync(memberId: memberId);
        var (_, _, otherId) = await NewLoanAsync();

        Assert.Equal([mine], await ListIdsAsync("", memberKey));
        Assert.Empty(await ListIdsAsync($"memberId={otherId}", memberKey));
        Assert.Equal(2, (await ListIdsAsync("")).Length);
    }

    [Fact]
    public async Task LOAN6_filters_and_sort_checkoutDate_descending_then_id()
    {
        var (early1, toolA, _) = await NewLoanAsync(days: 1);
        var (early2, _, _) = await NewLoanAsync(days: 1);
        await MoveClockAsync("2030-03-03T09:00:00Z");
        var (late, _, _) = await NewLoanAsync(days: 5);
        await ReturnAsync(early2);

        string[] expected = [late, .. new[] { early1, early2 }.Order(StringComparer.Ordinal)];
        Assert.Equal(expected, await ListIdsAsync("", limit: 1));
        Assert.Equal([early1], await ListIdsAsync("overdue=true"));
        Assert.Equal(3, (await ListIdsAsync("overdue=false")).Length);
        Assert.Equal([early2], await ListIdsAsync("status=returned"));
        Assert.Equal([early1], await ListIdsAsync($"toolId={toolA}"));
        Assert.Equal(3, (await ListIdsAsync("status=returned&status=active")).Length);
        Assert.Empty(await ListIdsAsync("memberId=nobody"));
    }

    [Theory]
    [InlineData("status=lost", "status")]
    [InlineData("overdue=yes", "overdue")]
    [InlineData("overdue=true&overdue=true", "overdue")]
    [InlineData("toolId=a&toolId=b", "toolId")]
    public async Task LOAN6_invalid_parameters(string query, string key) =>
        await Problem.AssertValidationAsync(await Api.GetAsync($"/loans?{query}", ApiClient.AdminKey), key);

    [Fact]
    public async Task PAGE3_overdue_false_is_the_same_as_absent()
    {
        await NewLoanAsync();
        await NewLoanAsync();
        var cursor = (await Api.GetJsonAsync("/loans?limit=1")).GetProperty("nextCursor").GetString();

        Assert.Equal(200, (int)(await Api.GetAsync($"/loans?limit=1&overdue=false&cursor={cursor}", ApiClient.AdminKey)).StatusCode);
    }
}
