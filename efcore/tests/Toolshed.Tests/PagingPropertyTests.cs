using System.Text.Json;
using Toolshed.Tests.Support;

namespace Toolshed.Tests;

/// <summary>
/// PAGE-2 as a property: random tools (with many ties in every sort key) paged through every sort with random page
/// sizes must come back in exactly the order computed here, independently, from the spec's rules.
/// </summary>
public class PagingPropertyTests(ApiFixture fixture) : ApiTest(fixture)
{
    private sealed record Item(string Id, string NameLower, long Fee, string CreatedAt);

    /// <summary>Compares strings by Unicode code point (GEN-10), unlike StringComparer.Ordinal, which compares UTF-16 units.</summary>
    private static readonly Comparer<string> CodePointComparer = Comparer<string>.Create((a, b) =>
    {
        using var x = a.EnumerateRunes().GetEnumerator();
        using var y = b.EnumerateRunes().GetEnumerator();
        while (true)
        {
            bool moreX = x.MoveNext(), moreY = y.MoveNext();
            if (!moreX || !moreY) return moreX.CompareTo(moreY);
            var c = x.Current.Value.CompareTo(y.Current.Value);
            if (c != 0) return c;
        }
    });

    [Fact]
    public async Task PAGE_2_walking_any_sort_with_any_page_size_returns_each_tool_once_in_order()
    {
        var random = new Random(5);
        // Names whose simple and full lower-case mappings agree (GEN-10), with case, space and astral variants.
        // U+E000 and U+FF21 (Ａ) sort after the astral U+1D400 in UTF-16 order, but before it by code point.
        string[] names = ["a", "A", "b", "ab", "a b", "Ab", "é", "É", "z", "\U0001D400x", "中", "\uE000", "\uFF21b"];
        var tools = new List<Item>();
        for (var i = 0; i < 45; i++)
        {
            if (i > 0 && i % 9 == 0) await Api.SetClockAsync($"2026-03-01T10:{i:D2}:00Z"); // groups of equal createdAt
            var name = names[random.Next(names.Length)];
            var r = await Api.Post("/tools", new
            {
                assetTag = $"PRP-{i:D4}",
                name,
                category = "garden",
                dailyFeeCents = random.Next(4),
                depositCents = 0,
            });
            Assert.Equal(201, r.Status);
            tools.Add(new Item(r.Str("id"), name.ToLowerInvariant(), r.Long("dailyFeeCents"), r.Str("createdAt")));
        }

        // The reference order: the key (strings by code point), then id ascending (GEN-10, TOOL-7).
        var byCodePoint = CodePointComparer;
        var expected = new Dictionary<string, List<Item>>
        {
            ["name"] = tools.OrderBy(t => t.NameLower, byCodePoint).ThenBy(t => t.Id, byCodePoint).ToList(),
            ["-name"] = tools.OrderByDescending(t => t.NameLower, byCodePoint).ThenBy(t => t.Id, byCodePoint).ToList(),
            ["dailyFeeCents"] = tools.OrderBy(t => t.Fee).ThenBy(t => t.Id, byCodePoint).ToList(),
            ["-dailyFeeCents"] = tools.OrderByDescending(t => t.Fee).ThenBy(t => t.Id, byCodePoint).ToList(),
            ["createdAt"] = tools.OrderBy(t => t.CreatedAt, byCodePoint).ThenBy(t => t.Id, byCodePoint).ToList(),
            ["-createdAt"] = tools.OrderByDescending(t => t.CreatedAt, byCodePoint).ThenBy(t => t.Id, byCodePoint).ToList(),
        };

        foreach (var (sort, order) in expected)
        {
            for (var walk = 0; walk < 3; walk++)
            {
                var limit = random.Next(1, 12);
                var seen = new List<string>();
                string? cursor = null;
                do
                {
                    var page = await Api.Get($"/tools?sort={Uri.EscapeDataString(sort)}&limit={limit}"
                                             + (cursor is null ? "" : $"&cursor={cursor}"));
                    Assert.Equal(200, page.Status);
                    var items = page.Json.GetProperty("items").EnumerateArray().ToList();
                    Assert.InRange(items.Count, 1, limit);
                    seen.AddRange(items.Select(item => item.GetProperty("id").GetString()!));
                    var next = page.Json.GetProperty("nextCursor");
                    cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
                    if (cursor is not null) Assert.Equal(limit, items.Count); // PAGE-1: only the last page may be short
                }
                while (cursor is not null);

                Assert.True(order.Select(t => t.Id).SequenceEqual(seen), $"sort {sort}, limit {limit}");
            }
        }
    }
}
