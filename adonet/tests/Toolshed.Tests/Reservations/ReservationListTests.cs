using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

public class ReservationListTests(ApiFixture fixture) : ReservationTestBase(fixture)
{
    private async Task<string[]> ListIdsAsync(string query, string key = ApiClient.AdminKey, int limit = 100)
    {
        var ids = new List<string>();
        string? cursor = null;
        do
        {
            var page = await Api.GetJsonAsync($"/reservations?{query}&limit={limit}" + (cursor is null ? "" : $"&cursor={cursor}"), key);
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(ApiClient.Id));
            var next = page.GetProperty("nextCursor");
            cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
        } while (cursor is not null);
        return ids.ToArray();
    }

    [Fact]
    public async Task RES10_member_sees_only_their_own_even_when_filtering_on_another()
    {
        var toolId = await ToolAsync();
        var (meId, meKey) = await Api.CreateMemberAsync();
        var (otherId, otherKey) = await Api.CreateMemberAsync();
        var mine = ApiClient.Id(await Api.ReserveAsync(meKey, toolId, Day(1), Day(2)));
        await Api.ReserveAsync(otherKey, toolId, Day(2), Day(3));

        Assert.Equal([mine], await ListIdsAsync("", meKey));
        Assert.Empty(await ListIdsAsync($"memberId={otherId}", meKey));
        Assert.Equal([mine], await ListIdsAsync($"memberId={meId}", meKey));
        Assert.Equal(2, (await ListIdsAsync("")).Length);
    }

    [Theory]
    [InlineData("memberId=nobody")]
    [InlineData("toolId=nothing")]
    [InlineData("memberId=")]
    [InlineData("toolId=")]
    public async Task RES10_unknown_or_empty_ids_give_an_empty_list(string query)
    {
        await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(1), Day(2));

        Assert.Empty(await ListIdsAsync(query));
    }

    [Fact]
    public async Task RES10_filters_by_tool_and_status_any_of()
    {
        var toolA = await ToolAsync();
        var toolB = await ToolAsync();
        var a1 = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolA, Day(1), Day(2)));
        var a2 = ApiClient.Id(await Api.ReserveAsync(ApiClient.AdminKey, toolA, Day(3), Day(4)));
        await Api.ReserveAsync(ApiClient.AdminKey, toolB, Day(1), Day(2));
        await Api.PostAsync($"/reservations/{a2}/cancel", ApiClient.AdminKey);

        Assert.Equal([a1, a2], await ListIdsAsync($"toolId={toolA}"));
        Assert.Equal([a2], await ListIdsAsync($"toolId={toolA}&status=cancelled"));
        Assert.Equal([a1, a2], await ListIdsAsync($"toolId={toolA}&status=cancelled&status=reserved"));
    }

    [Theory]
    [InlineData("memberId=a&memberId=b", "memberId")]
    [InlineData("toolId=a&toolId=a", "toolId")]
    [InlineData("status=Reserved", "status")]
    [InlineData("status=", "status")]
    public async Task RES10_invalid_parameters(string query, string key) =>
        await Problem.AssertValidationAsync(await Api.GetAsync($"/reservations?{query}", ApiClient.AdminKey), key);

    [Fact]
    public async Task RES10_sorted_by_start_date_then_id_across_pages()
    {
        var created = new List<(string Id, string Start)>();
        foreach (var start in new[] { 5, 1, 3, 1, 5, 1 })
        {
            var (memberId, _) = await Api.CreateMemberAsync();
            var r = await Api.ReserveAsync(ApiClient.AdminKey, await ToolAsync(), Day(start), Day(start + 1), memberId);
            created.Add((ApiClient.Id(r), Day(start)));
        }

        var walked = await ListIdsAsync("", limit: 2);

        var expected = created.OrderBy(c => c.Start, StringComparer.Ordinal).ThenBy(c => c.Id, StringComparer.Ordinal).Select(c => c.Id);
        Assert.Equal(expected, walked);
    }
}
