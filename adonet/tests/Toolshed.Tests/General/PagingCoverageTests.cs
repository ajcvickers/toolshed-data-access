using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.General;

public class PagingCoverageTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    [Theory]
    [InlineData("/tools")]
    [InlineData("/reservations")]
    [InlineData("/loans")]
    public async Task PAGE1_nextCursor_is_null_on_an_exact_fit(string path)
    {
        for (var i = 0; i < 2; i++)
        {
            var toolId = await ToolAsync();
            var (memberId, _) = await Api.CreateMemberAsync();
            await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(1), Day(2), memberId);
            await ApiClient.ExpectAsync(await WalkInAsync(await ToolAsync(), memberId, Day(1)), 201);
        }
        var count = (await Api.GetJsonAsync($"{path}?limit=100")).GetProperty("items").GetArrayLength();

        var page = await Api.GetJsonAsync($"{path}?limit={count}");

        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
        Assert.Equal(JsonValueKind.String, (await Api.GetJsonAsync($"{path}?limit={count - 1}")).GetProperty("nextCursor").ValueKind);
    }

    [Theory]
    [InlineData("/members", false)]
    [InlineData("/tools", false)]
    [InlineData("/reservations", false)]
    [InlineData("/loans", false)]
    [InlineData("/reservations", true)]
    [InlineData("/loans", true)]
    public async Task PAGE1_every_page_with_a_nextCursor_holds_exactly_limit_items(string path, bool asMember)
    {
        // v0.10 C-13. The member walks only their own items, which are interleaved with someone else's.
        var (memberId, memberKey) = await Api.CreateMemberAsync();
        var (otherId, _) = await Api.CreateMemberAsync();
        var (oddId, _) = await Api.CreateMemberAsync();
        // RES-4 allows each member 3 active reservations and loans together, so each gets 3 of the kind listed, and a
        // third member's one item makes every count odd so that the last page is short.
        for (var i = 0; i < 3; i++)
            foreach (var owner in i == 0 ? new[] { otherId, memberId, oddId } : [otherId, memberId])
            {
                var toolId = await ToolAsync(new { dailyFeeCents = 0 });
                if (path == "/loans") await ApiClient.ExpectAsync(await WalkInAsync(toolId, owner, Day(1)), 201);
                else await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(1), Day(2), owner);
            }
        for (var i = 0; i < 3; i++) await Api.CreateMemberAsync();
        var key = asMember ? memberKey : ApiClient.AdminKey;
        var expected = (await Api.GetJsonAsync($"{path}?limit=100", key)).GetProperty("items").GetArrayLength();

        var sizes = new List<int>();
        string? cursor = null;
        do
        {
            var page = await Api.GetJsonAsync($"{path}?limit=2" + (cursor is null ? "" : $"&cursor={cursor}"), key);
            var next = page.GetProperty("nextCursor");
            cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
            sizes.Add(page.GetProperty("items").GetArrayLength());
            if (cursor is not null) Assert.Equal(2, sizes[^1]);
        }
        while (cursor is not null && sizes.Count < 50);

        Assert.Null(cursor);
        Assert.InRange(sizes[^1], 1, 2);
        Assert.Equal(expected, sizes.Sum());
        if (asMember) Assert.Equal(3, sizes.Sum());
        Assert.True(sizes.Count >= 2 && sizes[^1] == 1, $"{path}: pages {string.Join(",", sizes)} end without a short page.");
    }

    [Fact]
    public async Task PAGE1_without_limit_every_page_with_a_nextCursor_holds_20_items()
    {
        for (var i = 0; i < 44; i++) await Api.CreateMemberAsync();

        var first = await Api.GetJsonAsync("/members");
        var second = await Api.GetJsonAsync($"/members?cursor={first.GetProperty("nextCursor").GetString()}");
        var third = await Api.GetJsonAsync($"/members?cursor={second.GetProperty("nextCursor").GetString()}");

        Assert.Equal([20, 20, 5], new[] { first, second, third }.Select(p => p.GetProperty("items").GetArrayLength()));
        Assert.Equal(JsonValueKind.Null, third.GetProperty("nextCursor").ValueKind);
    }

    [Theory]
    [InlineData("/members")]
    [InlineData("/tools")]
    [InlineData("/reservations")]
    [InlineData("/loans")]
    public async Task GEN16_repeated_cursor_is_validation_on_every_list(string path) =>
        await Problem.AssertValidationAsync(await Api.GetAsync($"{path}?cursor=abcdefghijklmnopqrst&cursor=abcdefghijklmnopqrst", ApiClient.AdminKey), "cursor");

    [Fact]
    public async Task PAGE2_an_item_leaving_the_filter_mid_walk_does_not_disturb_the_others()
    {
        var loans = new List<string>();
        for (var i = 0; i < 5; i++) loans.Add((await NewLoanAsync()).LoanId);
        var first = await Api.GetJsonAsync("/loans?status=active&limit=2");
        var seen = first.GetProperty("items").EnumerateArray().Select(ApiClient.Id).ToList();
        await ReturnAsync(loans.Except(seen).First());

        var cursor = first.GetProperty("nextCursor").GetString();
        while (cursor is not null)
        {
            var page = await Api.GetJsonAsync($"/loans?status=active&limit=2&cursor={cursor}");
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(ApiClient.Id));
            var next = page.GetProperty("nextCursor");
            cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
        }

        Assert.Equal(4, seen.Count);
        Assert.Equal(seen.Count, seen.Distinct().Count());
    }

    [Fact]
    public async Task PAGE3_loan_status_set_order_and_duplicates_do_not_matter()
    {
        for (var i = 0; i < 3; i++) await NewLoanAsync();
        var cursor = (await Api.GetJsonAsync("/loans?limit=1&status=active&status=returned")).GetProperty("nextCursor").GetString();

        Assert.Equal(200, (int)(await Api.GetAsync($"/loans?limit=1&status=returned&status=active&status=active&cursor={cursor}", ApiClient.AdminKey)).StatusCode);
        await Problem.AssertAsync(await Api.GetAsync($"/loans?limit=1&status=active&cursor={cursor}", ApiClient.AdminKey), 400, "invalid-cursor");
    }

    [Fact]
    public async Task PAGE3_a_members_own_memberId_filter_is_a_different_filter_from_none()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        for (var i = 0; i < 2; i++) await Api.ReserveAsync(key, await ToolAsync(), Day(1), Day(2));
        var cursor = (await Api.GetJsonAsync("/reservations?limit=1", key)).GetProperty("nextCursor").GetString();

        await Problem.AssertAsync(await Api.GetAsync($"/reservations?limit=1&memberId={memberId}&cursor={cursor}", key), 400, "invalid-cursor");
    }
}
