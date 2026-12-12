using System.Text.Json;
using Toolshed.Tests.Support;
using static Toolshed.Tests.Support.ApiHelpers;

namespace Toolshed.Tests;

public class ToolTests(ApiFixture fixture) : ApiTest(fixture)
{
    private static object Valid(string assetTag = "PWR-0042", object? extra = null) => new
    {
        assetTag,
        name = "Cordless drill 18V",
        category = "power-tools",
        dailyFeeCents = 300,
        depositCents = 5000,
    };

    [Fact]
    public async Task TOOL_1_create_201()
    {
        var r = await Api.Post("/tools", new
        {
            assetTag = "pwr-0042", name = "  Cordless drill  ", category = "power-tools",
            tags = new[] { "drill", "cordless", "drill" }, dailyFeeCents = 300.0, depositCents = 5000,
            id = "x", retired = true, createdAt = "2000-01-01T00:00:00Z",
        });
        Assert.Equal(201, r.Status);
        var id = r.Str("id");
        Assert.NotEqual("x", id);
        Assert.Equal($"/tools/{id}", r.Location);
        Assert.NotNull(r.ETag);
        Assert.Equal("PWR-0042", r.Str("assetTag"));
        Assert.Equal("Cordless drill", r.Str("name"));
        Assert.Equal(["cordless", "drill"], r.Json.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("good", r.Str("condition"));
        Assert.False(r.Json.GetProperty("retired").GetBoolean());
        Assert.Equal("2026-03-01T10:00:00Z", r.Str("createdAt"));
        Assert.Equal(300, r.Long("dailyFeeCents"));
        Assert.Equal(5000, r.Long("depositCents"));
        Assert.True(!r.Json.TryGetProperty("description", out var d) || d.ValueKind == System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task TOOL_1_member_forbidden_staff_allowed()
    {
        var m = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Post("/tools", Valid(), key: m.Key)).ProblemType);
        var s = await Api.NewMemberAsync("staff");
        Assert.Equal(201, (await Api.Post("/tools", Valid(), key: s.Key)).Status);
    }

    [Fact]
    public async Task TOOL_2_description_kept_verbatim()
    {
        var a = await Api.NewToolAsync(new { description = "  x  " });
        Assert.Equal("  x  ", (await Api.Get($"/tools/{a.Id}")).Str("description"));
        var b = await Api.NewToolAsync(new { description = "" });
        Assert.Equal("", (await Api.Get($"/tools/{b.Id}")).Str("description"));
    }

    [Fact]
    public async Task TOOL_2_validation_keys()
    {
        var r = await Api.Post("/tools", new
        {
            assetTag = "P-1", name = " ", category = "Garden", tags = new[] { "A" }, condition = "bad",
            dailyFeeCents = 100001, depositCents = -1, description = new string('d', 2001),
        });
        Assert.Equal(400, r.Status);
        Assert.Equal(["assetTag", "category", "condition", "dailyFeeCents", "depositCents", "description", "name", "tags"], r.ErrorKeys);
    }

    [Fact]
    public async Task TOOL_2_required_and_types()
    {
        var r = await Api.Post("/tools", new { tags = "x", condition = (string?)null, dailyFeeCents = "3", depositCents = 1.5 });
        Assert.Equal(["assetTag", "category", "dailyFeeCents", "depositCents", "name", "tags"], r.ErrorKeys);
    }

    [Fact]
    public async Task TOOL_2_asset_tag_pattern()
    {
        foreach (var ok in new[] { "ab-1234", "ABCD-123456" })
            Assert.Equal(201, (await Api.Post("/tools", Valid(ok))).Status);
        foreach (var bad in new[] { "A-1234", "ABCDE-1234", "AB-123", "AB-1234567", "AB_1234", "AB-1234\n", "ÄB-1234" })
            Assert.Equal(["assetTag"], (await Api.Post("/tools", Valid(bad))).ErrorKeys);
    }

    [Fact]
    public async Task TOOL_2_tags()
    {
        var distinct = Enumerable.Range(0, 11).Select(i => $"t{i}").ToArray();
        Assert.Equal(["tags"], (await Api.NewToolBody(new { tags = distinct })).ErrorKeys);
        var withDup = distinct.Take(10).Append("t0").ToArray();
        var r = await Api.NewToolBody(new { tags = withDup });
        Assert.Equal(201, r.Status);
        Assert.Equal(10, r.Json.GetProperty("tags").GetArrayLength());
        Assert.Equal(["tags"], (await Api.NewToolBody(new { tags = new object[] { "ok", 5 } })).ErrorKeys);
        Assert.Equal(["tags"], (await Api.NewToolBody(new { tags = new[] { new string('a', 31) } })).ErrorKeys);
        Assert.Equal(["tags"], (await Api.NewToolBody(new { tags = new[] { "" } })).ErrorKeys);
        var sorted = await Api.NewToolBody(new { tags = new[] { "b", "a-1", "a", "10", "1" } });
        Assert.Equal(["1", "10", "a", "a-1", "b"], sorted.Json.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(0, (await Api.NewToolBody(new { tags = (string[]?)null })).Json.GetProperty("tags").GetArrayLength());
    }

    [Fact]
    public async Task TOOL_2_huge_fee_is_validation()
    {
        var r = await Api.Raw(HttpMethod.Post, "/tools",
            "{\"assetTag\":\"AB-1234\",\"name\":\"n\",\"category\":\"garden\",\"dailyFeeCents\":1e299,\"depositCents\":-1e299}",
            ApiFixture.AdminKey);
        Assert.Equal(["dailyFeeCents", "depositCents"], r.ErrorKeys);
    }

    [Fact]
    public async Task TOOL_2_name_length_in_code_points()
    {
        Assert.Equal(201, (await Api.NewToolBody(new { name = Repeat("\U0001F600", 100) })).Status);
        Assert.Equal(["name"], (await Api.NewToolBody(new { name = Repeat("\U0001F600", 101) })).ErrorKeys);
    }

    [Fact]
    public async Task TOOL_2_duplicate_asset_tag_409()
    {
        Assert.Equal(201, (await Api.Post("/tools", Valid("pwr-0042"))).Status);
        var r = await Api.Post("/tools", Valid("PWR-0042"));
        Assert.Equal(409, r.Status);
        Assert.Equal("duplicate-asset-tag", r.ProblemType);
    }

    [Fact]
    public async Task TOOL_2_concurrent_duplicate_one_wins()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Api.Post("/tools", Valid("RACE-0001"))));
        Assert.Single(results, r => r.Status == 201);
        Assert.All(results.Where(r => r.Status != 201), r => Assert.Equal("duplicate-asset-tag", r.ProblemType));
    }

    // TOOL-2/4/5/6 edge probes.
    [Fact]
    public async Task TOOL_2_tool_write_edges()
    {
        // 11 tags with a duplicate -> 10 after de-dup is fine
        var tags = Enumerable.Range(0, 10).Select(i => $"t{i}").Append("t0").ToArray();
        var r = await Api.Post("/tools", new { assetTag = "ab-1234", name = "  x  ", category = "garden", tags, dailyFeeCents = 300.0, depositCents = 0 });
        Assert.Equal(201, r.Status);
        Assert.Equal("AB-1234", r.Str("assetTag"));
        Assert.Equal("x", r.Str("name"));
        Assert.Equal(10, r.Json.GetProperty("tags").GetArrayLength());
        Assert.Equal("good", r.Str("condition"));
        // case-insensitive duplicate
        Assert.Equal("duplicate-asset-tag", (await Api.Post("/tools", new { assetTag = "AB-1234", name = "y", category = "garden", dailyFeeCents = 1, depositCents = 0 })).ProblemType);
        // fractional / string fee
        Assert.Equal(["dailyFeeCents", "depositCents"], (await Api.Post("/tools", new { assetTag = "AB-1235", name = "y", category = "garden", dailyFeeCents = 1.5, depositCents = "0" })).ErrorKeys);
        Assert.Equal(["dailyFeeCents", "depositCents"], (await Api.Post("/tools", new { assetTag = "AB-1235", name = "y", category = "garden", dailyFeeCents = 100001, depositCents = 1000001 })).ErrorKeys);
        Assert.Equal(["assetTag", "category", "dailyFeeCents", "depositCents", "name"], (await Api.Post("/tools", new { assetTag = (string?)null, name = (string?)null, category = (string?)null, dailyFeeCents = (int?)null, depositCents = (int?)null })).ErrorKeys);
        Assert.Equal(["assetTag"], (await Api.Post("/tools", new { assetTag = "AB-1234\n", name = "y", category = "garden", dailyFeeCents = 1, depositCents = 0 })).ErrorKeys);
        Assert.Equal(["tags"], (await Api.Post("/tools", new { assetTag = "AB-1236", name = "y", category = "garden", dailyFeeCents = 1, depositCents = 0, tags = new object[] { "a", 1 } })).ErrorKeys);
        Assert.Equal(["description"], (await Api.Post("/tools", new { assetTag = "AB-1236", name = "y", category = "garden", dailyFeeCents = 1, depositCents = 0, description = new string('x', 2001) })).ErrorKeys);
        Assert.Equal(201, (await Api.Post("/tools", new { assetTag = "AB-1236", name = "y", category = "garden", dailyFeeCents = 1, depositCents = 0, description = string.Concat(Enumerable.Repeat("\U0001F600", 2000)) })).Status);

        // PATCH: null required -> validation; description null removes; tags null invalid; ETag unchanged on no-op
        var t = await Api.NewToolAsync(new { description = "d" });
        var p = await Api.Patch($"/tools/{t.Id}", new { name = (string?)null, tags = (string[]?)null, condition = (string?)null, category = (string?)null, assetTag = (string?)null, dailyFeeCents = (int?)null, depositCents = (int?)null }, ifMatch: t.ETag);
        Assert.Equal(["assetTag", "category", "condition", "dailyFeeCents", "depositCents", "name", "tags"], p.ErrorKeys);
        p = await Api.Patch($"/tools/{t.Id}", new { description = (string?)null, id = "zzz", retired = true, createdAt = "x" }, ifMatch: t.ETag);
        Assert.Equal(200, p.Status);
        Assert.True(!p.Json.TryGetProperty("description", out var dd) || dd.ValueKind == JsonValueKind.Null);
        Assert.False(p.Json.GetProperty("retired").GetBoolean());
        Assert.Equal(t.Id, p.Str("id"));
        Assert.NotEqual(t.ETag, p.ETag);
        var p2 = await Api.Patch($"/tools/{t.Id}", new { assetTag = t.AssetTag.ToLowerInvariant() }, ifMatch: p.ETag);
        Assert.Equal(200, p2.Status);
        Assert.Equal(p.ETag, p2.ETag);
        // 412 wins over validation, 428 when missing
        Assert.Equal("precondition-failed", (await Api.Patch($"/tools/{t.Id}", new { name = "" }, ifMatch: "\"nope\"")).ProblemType);
        Assert.Equal("precondition-required", (await Api.Patch($"/tools/{t.Id}", new { name = "" })).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Patch($"/tools/{t.Id}", new { name = "" }, ifMatch: "W/" + p2.ETag)).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Patch($"/tools/{t.Id}", new { name = "" }, ifMatch: "*")).ProblemType);
        // In-use: reservation, then retire 409
        var u = await Api.NewToolAsync();
        await Api.ReserveOk(u.Id, "2026-03-02", "2026-03-03");
        Assert.Equal("tool-in-use", (await Api.Delete($"/tools/{u.Id}", ifMatch: u.ETag)).ProblemType);
        // after the reservation expires (clock moves to 03-03), the tool can be retired
        await Api.SetClockAsync("2026-03-03T00:00:01Z");
        Assert.Equal(204, (await Api.Delete($"/tools/{u.Id}", ifMatch: u.ETag)).Status);
        var g = await Api.Get($"/tools/{u.Id}");
        Assert.True(g.Json.GetProperty("retired").GetBoolean());
        Assert.NotEqual(u.ETag, g.ETag);
        Assert.Equal(204, (await Api.Delete($"/tools/{u.Id}", ifMatch: g.ETag)).Status);
        Assert.Equal(g.ETag, (await Api.Get($"/tools/{u.Id}")).ETag);
        Assert.Equal("precondition-failed", (await Api.Delete($"/tools/{u.Id}", ifMatch: u.ETag)).ProblemType);
    }

    [Fact]
    public async Task TOOL_2_concurrent_patch_and_create_same_tag()
    {
        var tools = new List<NewTool>();
        for (var i = 0; i < 8; i++) tools.Add(await Api.NewToolAsync());
        var tasks = tools.Select(t => Api.Patch($"/tools/{t.Id}", new { assetTag = "zz-9999" }, ifMatch: t.ETag))
            .Concat(Enumerable.Range(0, 4).Select(_ => Api.Post("/tools", new { assetTag = "ZZ-9999", name = "n", category = "garden", dailyFeeCents = 1, depositCents = 1 })))
            .ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.Single(results, r => r.Status is 200 or 201);
        Assert.All(results.Where(r => r.Status is not (200 or 201)), r => Assert.Equal("duplicate-asset-tag", r.ProblemType));
    }

    [Fact]
    public async Task TOOL_3_get_and_304()
    {
        var t = await Api.NewToolAsync();
        var m = await Api.NewMemberAsync();
        var r = await Api.Get($"/tools/{t.Id}", key: m.Key);
        Assert.Equal(200, r.Status);
        Assert.Equal(t.ETag, r.ETag);
        Assert.Equal(304, (await Api.Get($"/tools/{t.Id}", ifNoneMatch: t.ETag)).Status);
        Assert.Equal("not-found", (await Api.Get("/tools/nope")).ProblemType);
    }

    [Fact]
    public async Task TOOL_4_patch_merge_semantics()
    {
        var t = await Api.NewToolAsync(new { description = "d", tags = new[] { "x", "y" } });
        var r = await Api.Patch($"/tools/{t.Id}", new { description = (string?)null, tags = new[] { "a" }, name = " Renamed " }, ifMatch: t.ETag);
        Assert.Equal(200, r.Status);
        Assert.True(!r.Json.TryGetProperty("description", out var d) || d.ValueKind == System.Text.Json.JsonValueKind.Null);
        Assert.Equal(["a"], r.Json.GetProperty("tags").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("Renamed", r.Str("name"));
        Assert.NotEqual(t.ETag, r.ETag);

        var nulls = await Api.Patch($"/tools/{t.Id}", new
        {
            name = (string?)null, tags = (string[]?)null, condition = (string?)null, assetTag = (string?)null,
            category = (string?)null, dailyFeeCents = (int?)null, depositCents = (int?)null,
        }, ifMatch: r.ETag);
        Assert.Equal(["assetTag", "category", "condition", "dailyFeeCents", "depositCents", "name", "tags"], nulls.ErrorKeys);
    }

    [Fact]
    public async Task TOOL_4_noop_patch_keeps_etag()
    {
        var t = await Api.NewToolAsync(new { tags = new[] { "b", "a" } });
        var current = await Api.Get($"/tools/{t.Id}");
        var r = await Api.Patch($"/tools/{t.Id}", new { name = current.Str("name"), tags = new[] { "a", "b", "a" }, assetTag = t.AssetTag.ToLowerInvariant() }, ifMatch: t.ETag);
        Assert.Equal(200, r.Status);
        Assert.Equal(t.ETag, r.ETag);
    }

    [Fact]
    public async Task ETAG_4_concurrent_tool_patches_one_wins()
    {
        var t = await Api.NewToolAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            Api.Patch($"/tools/{t.Id}", new { name = $"Name {i}" }, ifMatch: t.ETag)));
        Assert.Single(results, r => r.Status == 200);
        Assert.All(results.Where(r => r.Status != 200), r => Assert.Equal("precondition-failed", r.ProblemType));
    }

    [Fact]
    public async Task TOOL_4_patch_to_taken_tag_409_but_retired_tool_skips_check()
    {
        var a = await Api.NewToolAsync();
        var b = await Api.NewToolAsync();
        var r = await Api.Patch($"/tools/{b.Id}", new { assetTag = a.AssetTag }, ifMatch: b.ETag);
        Assert.Equal("duplicate-asset-tag", r.ProblemType);

        Assert.Equal(204, (await Api.Delete($"/tools/{b.Id}", ifMatch: b.ETag)).Status);
        var retiredEtag = (await Api.Get($"/tools/{b.Id}")).ETag;
        var retiredPatch = await Api.Patch($"/tools/{b.Id}", new { assetTag = a.AssetTag }, ifMatch: retiredEtag);
        Assert.Equal(200, retiredPatch.Status);
        Assert.Equal(a.AssetTag, retiredPatch.Str("assetTag"));
    }

    [Fact]
    public async Task TOOL_4_permissions_and_preconditions()
    {
        var t = await Api.NewToolAsync();
        var m = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Patch($"/tools/{t.Id}", new { name = "x" }, key: m.Key, ifMatch: t.ETag)).ProblemType);
        Assert.Equal("precondition-required", (await Api.Patch($"/tools/{t.Id}", new { name = "x" })).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Patch($"/tools/{t.Id}", new { name = "x" }, ifMatch: "\"nope\"")).ProblemType);
        Assert.Equal("not-found", (await Api.Patch("/tools/nope", new { name = "x" }, ifMatch: t.ETag)).ProblemType);
    }

    [Fact]
    public async Task TOOL_5_retire_204_and_reuse_tag()
    {
        var t = await Api.NewToolAsync();
        var r = await Api.Delete($"/tools/{t.Id}", ifMatch: t.ETag);
        Assert.Equal(204, r.Status);
        var after = await Api.Get($"/tools/{t.Id}");
        Assert.True(after.Json.GetProperty("retired").GetBoolean());
        Assert.NotEqual(t.ETag, after.ETag);
        Assert.Equal(201, (await Api.Post("/tools", Valid(t.AssetTag))).Status);
    }

    [Fact]
    public async Task TOOL_5_retire_retired_still_needs_if_match()
    {
        var t = await Api.NewToolAsync();
        await Api.Delete($"/tools/{t.Id}", ifMatch: t.ETag);
        Assert.Equal("precondition-required", (await Api.Delete($"/tools/{t.Id}")).ProblemType);
        var etag = (await Api.Get($"/tools/{t.Id}")).ETag;
        Assert.Equal(204, (await Api.Delete($"/tools/{t.Id}", ifMatch: etag)).Status);
        Assert.Equal(etag, (await Api.Get($"/tools/{t.Id}")).ETag);
    }

    [Fact]
    public async Task TOOL_5_member_forbidden_and_unknown_404()
    {
        var t = await Api.NewToolAsync();
        var m = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Delete($"/tools/{t.Id}", key: m.Key, ifMatch: t.ETag)).ProblemType);
        Assert.Equal("not-found", (await Api.Delete("/tools/nope", ifMatch: t.ETag)).ProblemType);
    }

    [Fact]
    public async Task TOOL_5_active_loan_blocks_retire()
    {
        var t = await Api.NewToolAsync();
        await Api.WalkInOk(t.Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        Assert.Equal("tool-in-use", (await Api.Delete($"/tools/{t.Id}", ifMatch: t.ETag)).ProblemType);
    }

    [Fact]
    public async Task TOOL_5_tool_in_use()
    {
        var t = await Api.NewToolAsync();
        var id = await Api.ReserveOk(t.Id, "2026-03-10", "2026-03-11");
        Assert.Equal("tool-in-use", (await Api.Delete($"/tools/{t.Id}", ifMatch: t.ETag)).ProblemType);
        await Api.Post($"/reservations/{id}/cancel");
        Assert.Equal(204, (await Api.Delete($"/tools/{t.Id}", ifMatch: t.ETag)).Status);
    }

    // TOOL-4 / TOOL-1: retired and createdAt stay read-only in a PATCH; a live tool can take a retired tool's tag;
    // a retired tool skips the uniqueness check; a live duplicate is still 409 on PATCH and create.
    [Fact]
    public async Task TOOL_4_retired_is_read_only_and_a_retired_tools_tag_is_free()
    {
        var old = await Api.NewToolAsync(new { assetTag = "OLD-0001" });
        Assert.Equal(204, (await Api.Delete($"/tools/{old.Id}", ifMatch: old.ETag)).Status);
        var etag = (await Api.Get($"/tools/{old.Id}")).ETag;
        var p = await Api.Patch($"/tools/{old.Id}", new { retired = false, name = "Still retired", createdAt = "2000-01-01T00:00:00Z" }, ifMatch: etag);
        Assert.Equal(200, p.Status);
        Assert.True(p.Json.GetProperty("retired").GetBoolean());
        Assert.Equal("2026-03-01T10:00:00Z", p.Str("createdAt"));
        var n = await Api.NewToolAsync();
        var q = await Api.Patch($"/tools/{n.Id}", new { assetTag = "old-0001" }, ifMatch: n.ETag);
        Assert.Equal(200, q.Status);
        Assert.Equal("OLD-0001", q.Str("assetTag"));
        // the retired tool, whose tag a live tool now has, can still be patched with that tag
        Assert.Equal(200, (await Api.Patch($"/tools/{old.Id}", new { assetTag = "OLD-0001", name = "x" }, ifMatch: p.ETag)).Status);
        await Api.NewToolAsync(new { assetTag = "LIV-0001" });
        Assert.Equal("duplicate-asset-tag", (await Api.Patch($"/tools/{n.Id}", new { assetTag = "liv-0001" }, ifMatch: q.ETag)).ProblemType);
        Assert.Equal("duplicate-asset-tag", (await Api.Post("/tools", new { assetTag = "Old-0001", name = "n", category = "garden", dailyFeeCents = 0, depositCents = 0 })).ProblemType);
    }

    // TOOL-5: only reserved reservations and active loans block retiring; a returned loan and a cancelled reservation don't.
    [Fact]
    public async Task TOOL_5_returned_loans_and_cancelled_reservations_do_not_block_retiring()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var res = await Api.ReserveOk(t.Id, "2026-03-01", "2026-03-02", memberId: m.Id);
        var loan = await Api.CheckoutOk(res);
        Assert.Equal(200, (await Api.Return(loan)).Status);
        var cancelled = await Api.ReserveOk(t.Id, "2026-03-05", "2026-03-06", memberId: m.Id);
        Assert.Equal(200, (await Api.Post($"/reservations/{cancelled}/cancel")).Status);
        var etag = (await Api.Get($"/tools/{t.Id}")).ETag;
        Assert.Equal(204, (await Api.Delete($"/tools/{t.Id}", ifMatch: etag)).Status);
    }

    // TOOL-3: a member can get a retired tool by id.
    [Fact]
    public async Task TOOL_3_a_member_can_get_a_retired_tool()
    {
        var t = await Api.NewToolAsync();
        await Api.Delete($"/tools/{t.Id}", ifMatch: t.ETag);
        var m = await Api.NewMemberAsync();
        var r = await Api.Get($"/tools/{t.Id}", key: m.Key);
        Assert.Equal(200, r.Status);
        Assert.True(r.Json.GetProperty("retired").GetBoolean());
    }
}

internal static class ToolTestExtensions
{
    public static Task<Resp> NewToolBody(this Support.Api api, object overrides)
    {
        var body = new Dictionary<string, object?>
        {
            ["assetTag"] = ToolHelpers.NextAssetTag(), ["name"] = "Tool", ["category"] = "garden",
            ["dailyFeeCents"] = 100, ["depositCents"] = 0,
        };
        foreach (var p in overrides.GetType().GetProperties()) body[p.Name] = p.GetValue(overrides);
        return api.Post("/tools", body);
    }
}
