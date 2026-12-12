using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class MemberListTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private async Task<List<JsonElement>> WalkAsync(string query, int limit, string key = ApiClient.AdminKey)
    {
        var items = new List<JsonElement>();
        string? cursor = null;
        var separator = query.Length == 0 ? "?" : "&";
        do
        {
            var path = $"/members{(query.Length == 0 ? "" : "?" + query)}{separator}limit={limit}"
                + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            var page = await Api.GetJsonAsync(path, key);
            var pageItems = page.GetProperty("items").EnumerateArray().ToList();
            var next = page.GetProperty("nextCursor");
            cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
            if (cursor is not null) Assert.NotEmpty(pageItems);
            items.AddRange(pageItems);
        } while (cursor is not null);
        return items;
    }

    private static string[] Ids(IEnumerable<JsonElement> items) => items.Select(i => i.GetProperty("id").GetString()!).ToArray();

    [Fact]
    public async Task MEM6_member_role_gets_403()
    {
        var (_, key) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await Api.GetAsync("/members", key), 403, "forbidden");
    }

    [Fact]
    public async Task MEM6_lists_every_member_sorted_by_createdAt_then_id()
    {
        for (var i = 0; i < 6; i++) await Api.CreateMemberAsync();

        var walked = await WalkAsync("", limit: 2);
        var all = (await Api.GetJsonAsync("/members?limit=100")).GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(7, walked.Count);
        Assert.Equal(Ids(all), Ids(walked));
        var expected = walked
            .OrderBy(m => m.GetProperty("createdAt").GetString(), StringComparer.Ordinal)
            .ThenBy(m => m.GetProperty("id").GetString(), StringComparer.Ordinal);
        Assert.Equal(Ids(expected), Ids(walked));
        Assert.True(walked[0].TryGetProperty("balanceCents", out _));
    }

    [Fact]
    public async Task PAGE1_default_limit_is_20_and_nextCursor_is_null_on_exact_fit()
    {
        for (var i = 0; i < 19; i++) await Api.CreateMemberAsync();

        var page = await Api.GetJsonAsync("/members");

        Assert.Equal(20, page.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task PAGE1_cursor_shape()
    {
        await Api.CreateMemberAsync();

        var cursor = (await Api.GetJsonAsync("/members?limit=1")).GetProperty("nextCursor").GetString()!;

        Assert.InRange(cursor.Length, 16, 512);
        Assert.Matches("^[A-Za-z0-9._~-]+$", cursor);
    }

    [Fact]
    public async Task MEM6_filters_by_role_and_status()
    {
        var (staffId, _) = await Api.CreateMemberAsync("staff");
        var (suspendedId, _) = await Api.CreateMemberAsync();
        await Api.SuspendAsync(suspendedId);
        await Api.CreateMemberAsync();

        var staffOrAdmin = Ids(await WalkAsync("role=staff&role=admin", 10));
        var suspended = Ids(await WalkAsync("status=suspended", 10));

        Assert.Equal(2, staffOrAdmin.Length);
        Assert.Contains(staffId, staffOrAdmin);
        Assert.Equal([suspendedId], suspended);
    }

    [Theory]
    [InlineData("%25", "100%")]
    [InlineData("_", "a_b")]
    [InlineData("%27", "O'Brien")]
    [InlineData("%C3%89MILE", "émile")]
    [InlineData("EXAMPLE.ORG", "x@Example.org")]
    public async Task MEM6_q_is_literal_case_insensitive_substring_of_email_or_name(string q, string present)
    {
        var (matchId, _) = present.Contains('@')
            ? await Api.CreateMemberAsync(email: present)
            : await Api.CreateMemberAsync(displayName: present);
        await Api.CreateMemberAsync(displayName: "Nothing here");

        var found = Ids(await WalkAsync($"q={q}", 10));

        Assert.Equal([matchId], found);
    }

    [Fact]
    public async Task GEN16_empty_q_and_cursor_are_absent()
    {
        await Api.CreateMemberAsync();

        var page = await Api.GetJsonAsync("/members?q=&cursor=");

        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData("role=bogus", "role")]
    [InlineData("status=Active", "status")]
    [InlineData("q=a&q=b", "q")]
    [InlineData("limit=0", "limit")]
    [InlineData("limit=101", "limit")]
    [InlineData("limit=abc", "limit")]
    [InlineData("limit=1.0", "limit")]
    [InlineData("role=x&limit=0", "role", "limit")]
    public async Task GEN7_invalid_query_parameters(string query, params string[] keys) =>
        await Problem.AssertValidationAsync(await Api.GetAsync($"/members?{query}", ApiClient.AdminKey), keys);

    [Fact]
    public async Task GEN16_repeated_cursor_is_validation_not_invalid_cursor()
    {
        await Api.CreateMemberAsync();
        var cursor = (await Api.GetJsonAsync("/members?limit=1")).GetProperty("nextCursor").GetString();

        var response = await Api.GetAsync($"/members?limit=1&cursor={cursor}&cursor={cursor}", ApiClient.AdminKey);

        await Problem.AssertValidationAsync(response, "cursor");
    }

    [Fact]
    public async Task PAGE3_cursor_with_different_filters_is_invalid_cursor()
    {
        await Api.CreateMemberAsync();
        var cursor = (await Api.GetJsonAsync("/members?limit=1")).GetProperty("nextCursor").GetString();

        await Problem.AssertAsync(await Api.GetAsync($"/members?limit=1&role=member&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
        await Problem.AssertAsync(await Api.GetAsync($"/members?limit=1&role=member&role=staff&role=admin&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
    }

    [Fact]
    public async Task PAGE3_limit_may_differ_and_repeat_order_does_not_matter()
    {
        await Api.CreateMemberAsync("staff");
        await Api.CreateMemberAsync("staff");
        var cursor = (await Api.GetJsonAsync("/members?limit=1&role=staff&role=admin")).GetProperty("nextCursor").GetString();

        var response = await Api.GetAsync($"/members?limit=5&role=admin&role=staff&role=admin&cursor={cursor}&unknown=1", ApiClient.AdminKey);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(2, (await ApiClient.JsonAsync(response)).GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData("change")]
    [InlineData("insert")]
    [InlineData("delete")]
    [InlineData("garbage")]
    public async Task PAGE3_tampered_cursor_is_invalid_cursor(string tamper)
    {
        await Api.CreateMemberAsync();
        var cursor = (await Api.GetJsonAsync("/members?limit=1")).GetProperty("nextCursor").GetString()!;
        var mid = cursor.Length / 2;
        var tampered = tamper switch
        {
            "change" => cursor[..mid] + (cursor[mid] == 'x' ? 'y' : 'x') + cursor[(mid + 1)..],
            "insert" => cursor[..mid] + "a" + cursor[mid..],
            "delete" => cursor[..mid] + cursor[(mid + 1)..],
            _ => "%E2%98%83not*a*cursor",
        };

        var response = await Api.GetAsync($"/members?limit=1&cursor={tampered}", ApiClient.AdminKey);

        await Problem.AssertAsync(response, 400, "invalid-cursor");
    }

    [Fact]
    public async Task GEN8_validation_comes_before_invalid_cursor() =>
        await Problem.AssertValidationAsync(await Api.GetAsync("/members?limit=0&cursor=bogus", ApiClient.AdminKey), "limit");

    [Fact]
    public async Task PAGE2_insert_during_walk_neither_duplicates_nor_skips()
    {
        for (var i = 0; i < 4; i++) await Api.CreateMemberAsync();
        var first = await Api.GetJsonAsync("/members?limit=2");
        var seen = Ids(first.GetProperty("items").EnumerateArray()).ToList();
        var cursor = first.GetProperty("nextCursor").GetString();

        await Api.CreateMemberAsync();
        while (cursor is not null)
        {
            var page = await Api.GetJsonAsync($"/members?limit=2&cursor={cursor}");
            seen.AddRange(Ids(page.GetProperty("items").EnumerateArray()));
            var next = page.GetProperty("nextCursor");
            cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
        }

        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.Equal(6, seen.Count);
    }
}
