using System.Text.Json;
using Toolshed.Tests.Support;

namespace Toolshed.Tests;

public class ToolImportTests(ApiFixture fixture) : ApiTest(fixture)
{
    private static Dictionary<string, object?> Item(string assetTag, string name = "Tool") => new()
    {
        ["assetTag"] = assetTag, ["name"] = name, ["category"] = "garden", ["dailyFeeCents"] = 100, ["depositCents"] = 0,
    };

    [Fact]
    public async Task TOOL_6_import_happy()
    {
        var r = await Api.Post("/tools/import", new { tools = new[] { Item("aa-1000", "C"), Item("AA-1001", "A"), Item("AA-1002", "B") } });
        Assert.Equal(201, r.Status);
        Assert.Null(r.Location);
        Assert.Equal(["C", "A", "B"], r.Items.Select(i => i.GetProperty("name").GetString()));
        Assert.Equal("AA-1000", r.Items[0].GetProperty("assetTag").GetString());
        Assert.Equal(200, (await Api.Get($"/tools/{r.Items[2].GetProperty("id").GetString()}")).Status);
    }

    [Fact]
    public async Task TOOL_6_import_errors_and_nothing_created()
    {
        var bad = Item("PWR-9999");
        bad["name"] = null;
        bad["tags"] = new[] { "X" };
        var r = await Api.Post("/tools/import", new
        {
            tools = new object[] { Item("PWR-1000"), 5, Item("pwr-1000"), bad, Item("bad") },
        });
        Assert.Equal(400, r.Status);
        Assert.Equal(["tools[0].assetTag", "tools[1]", "tools[2].assetTag", "tools[3].name", "tools[3].tags", "tools[4].assetTag"], r.ErrorKeys);
        var check = await Api.Post("/tools/import", new { tools = new[] { Item("PWR-1000") } });
        Assert.Equal(201, check.Status);
    }

    [Fact]
    public async Task TOOL_6_import_existing_tag()
    {
        await Api.NewToolAsync(new { assetTag = "PWR-2000" });
        var r = await Api.Post("/tools/import", new { tools = new[] { Item("pwr-2000"), Item("PWR-2001") } });
        Assert.Equal(["tools[0].assetTag"], r.ErrorKeys);
    }

    [Fact]
    public async Task TOOL_6_retired_tag_is_reusable()
    {
        var t = await Api.NewToolAsync(new { assetTag = "PWR-3000" });
        await Api.Delete($"/tools/{t.Id}", ifMatch: t.ETag);
        Assert.Equal(201, (await Api.Post("/tools/import", new { tools = new[] { Item("PWR-3000") } })).Status);
    }

    [Fact]
    public async Task TOOL_6_tools_key_only()
    {
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { tools = "x" })).ErrorKeys);
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { tools = Array.Empty<object>() })).ErrorKeys);
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { })).ErrorKeys);
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { tools = (object?)null })).ErrorKeys);
        var tooMany = Enumerable.Range(0, 501).Select(i => (object)5).ToArray();
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { tools = tooMany })).ErrorKeys);
    }

    [Fact]
    public async Task TOOL_6_five_hundred_items_ok()
    {
        var items = Enumerable.Range(0, 500).Select(i => Item($"IMP-{i:D4}")).ToArray();
        var r = await Api.Post("/tools/import", new { tools = items });
        Assert.Equal(201, r.Status);
        Assert.Equal(500, r.Items.Length);
    }

    [Fact]
    public async Task TOOL_6_member_forbidden()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Post("/tools/import", new { tools = "x" }, key: m.Key)).ProblemType);
    }

    [Fact]
    public async Task TOOL_6_import_edges()
    {
        var existing = await Api.NewToolAsync();
        object Item(string tag) => new { assetTag = tag, name = "n", category = "garden", dailyFeeCents = 1, depositCents = 1 };
        var r = await Api.Post("/tools/import", new
        {
            tools = new object?[]
            {
                Item("ab-0001"), Item("AB-0001"), null, 5, Item(existing.AssetTag.ToLowerInvariant()), Item("bad"), Item("bad"),
                new { assetTag = "CD-0001", name = "", category = "x", dailyFeeCents = -1, depositCents = 1.5, tags = new[] { "A" }, condition = "meh", description = 3 },
            },
        });
        Assert.Equal(400, r.Status);
        Assert.Equal(["tools[0].assetTag", "tools[1].assetTag", "tools[2]", "tools[3]", "tools[4].assetTag", "tools[5].assetTag", "tools[6].assetTag",
            "tools[7].category", "tools[7].condition", "tools[7].dailyFeeCents", "tools[7].depositCents", "tools[7].description", "tools[7].name", "tools[7].tags"], r.ErrorKeys);
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { tools = (object?)null })).ErrorKeys);
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { tools = new { } })).ErrorKeys);
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { })).ErrorKeys);
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { tools = Array.Empty<object>() })).ErrorKeys);
        Assert.Equal(["tools"], (await Api.Post("/tools/import", new { tools = Enumerable.Range(0, 501).Select(i => (object)5).ToArray() })).ErrorKeys);
        Assert.Single((await Api.Get("/tools?includeRetired=true")).Items);
        var ok = await Api.Post("/tools/import", new { tools = new[] { Item("zz-0002"), Item("aa-0001") } });
        Assert.Equal(201, ok.Status);
        Assert.Null(ok.Location);
        Assert.Equal(["ZZ-0002", "AA-0001"], ok.Items.Select(i => i.GetProperty("assetTag").GetString()!).ToArray());
    }

    // TOOL-6: imported items are full tool resources with defaults (read-only id/retired ignored, trimmed name, upper-cased tag,
    // sorted de-duplicated tags, createdAt, usable ETag); tags that don't match the pattern take no part in duplicate checks.
    [Fact]
    public async Task TOOL_6_items_are_full_tools_with_defaults_and_invalid_tags_skip_duplicate_checks()
    {
        var r = await Api.Post("/tools/import", new
        {
            tools = new object[]
            {
                new { assetTag = "imp-0001", name = " A ", category = "garden", dailyFeeCents = 1, depositCents = 2, id = "x", retired = true, condition = (string?)null, tags = (string[]?)null, description = (string?)null },
                new { assetTag = "IMP-0002", name = "B", category = "ladders", dailyFeeCents = 0, depositCents = 0, tags = new[] { "b", "a", "b" }, condition = "worn", description = "" },
            },
        });
        Assert.Equal(201, r.Status);
        Assert.Equal("application/json", r.MediaType);
        var a = r.Items[0];
        Assert.NotEqual("x", a.GetProperty("id").GetString());
        Assert.Equal("IMP-0001", a.GetProperty("assetTag").GetString());
        Assert.Equal("A", a.GetProperty("name").GetString());
        Assert.Equal("good", a.GetProperty("condition").GetString());
        Assert.False(a.GetProperty("retired").GetBoolean());
        Assert.Equal(0, a.GetProperty("tags").GetArrayLength());
        Assert.Equal("2026-03-01T10:00:00Z", a.GetProperty("createdAt").GetString());
        Assert.True(!a.TryGetProperty("description", out var d) || d.ValueKind == JsonValueKind.Null);
        var b = r.Items[1];
        Assert.Equal(["a", "b"], b.GetProperty("tags").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("", b.GetProperty("description").GetString());
        Assert.Equal("worn", b.GetProperty("condition").GetString());
        var g = await Api.Get($"/tools/{a.GetProperty("id").GetString()}");
        Assert.Equal(200, (await Api.Patch($"/tools/{a.GetProperty("id").GetString()}", new { name = "Z" }, ifMatch: g.ETag)).Status);

        var bad = await Api.Post("/tools/import", new
        {
            tools = new object[]
            {
                new { assetTag = "NEW-0009", name = "n", category = "garden", dailyFeeCents = 1, depositCents = 1 },
                new { assetTag = "NEW-0009 ", name = "n", category = "garden", dailyFeeCents = 1, depositCents = 1 },
                new { assetTag = "imp-0001 ", name = "n", category = "garden", dailyFeeCents = 1, depositCents = 1 },
            },
        });
        Assert.Equal(["tools[1].assetTag", "tools[2].assetTag"], bad.ErrorKeys);
    }
}
