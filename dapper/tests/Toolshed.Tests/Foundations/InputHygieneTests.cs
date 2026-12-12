using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Foundations;

/// <summary>
/// Strings PostgreSQL cannot store (U+0000) or that are not valid Unicode (an unpaired surrogate) are client errors, never
/// 500s: 400 for body and query inputs, 404 for path IDs (GEN-3, GEN-7). Today is 2030-03-01.
/// </summary>
public class InputHygieneTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("/members/a%01b")]
    [InlineData("/tools/a%01b")]
    [InlineData("/reservations/a%01b")]
    [InlineData("/loans/a%01b")]
    [InlineData("/tools/x%20y")]
    [InlineData("/members/caf%C3%A9")]
    public async Task A_path_id_that_cannot_be_an_id_is_not_found(string path)
    {
        await (await app.Admin().GetAsync(path)).ShouldBeProblemAsync(404, "not-found");
    }

    [Theory]
    [InlineData("/ledger-entries/a%01b/waive")]
    [InlineData("/reservations/a%01b/cancel")]
    [InlineData("/loans/a%01b/return")]
    public async Task An_action_on_an_impossible_id_is_not_found(string path)
    {
        await (await app.Admin().SendJsonAsync(HttpMethod.Post, path, """{"condition":"good"}""")).ShouldBeProblemAsync(404, "not-found");
    }

    [Theory]
    [InlineData("""{"email":"a@b.c","displayName":"X\u0000Y","role":"member"}""", "displayName")]
    [InlineData("""{"email":"a@b.c","displayName":"X\ud800Y","role":"member"}""", "displayName")]
    [InlineData("""{"email":"a\udc00@b.c","displayName":"X","role":"member"}""", "email")]
    public async Task A_body_string_that_cannot_be_stored_is_a_validation_error(string json, string key)
    {
        var response = await app.Admin().SendJsonAsync(HttpMethod.Post, "/members", json);

        await CreateMemberTests.AssertValidationKeysAsync(response, [key]);
    }

    [Fact]
    public async Task A_tag_that_cannot_be_stored_is_keyed_by_tags()
    {
        var json = $$"""{"assetTag":"{{TestTools.NewAssetTag()}}","name":"N","category":"other","dailyFeeCents":0,"depositCents":0,"tags":["a\u0000"],"description":"d\ud800"}""";

        var response = await app.Admin().SendJsonAsync(HttpMethod.Post, "/tools", json);

        await CreateMemberTests.AssertValidationKeysAsync(response, ["description", "tags"]);
    }

    [Theory]
    [InlineData("""{"toolId":"a\u0000b","startDate":"2030-03-02","endDate":"2030-03-03"}""", "toolId")]
    [InlineData("""{"toolId":"x y","startDate":"2030-03-02","endDate":"2030-03-03"}""", "toolId")]
    public async Task A_referenced_id_that_cannot_exist_is_a_validation_error(string json, string key)
    {
        var response = await app.As(_staff).SendJsonAsync(HttpMethod.Post, "/reservations", json);

        await CreateMemberTests.AssertValidationKeysAsync(response, [key]);
    }

    [Fact]
    public async Task A_reservation_id_with_u0000_is_a_validation_error()
    {
        var response = await app.As(_staff).SendJsonAsync(HttpMethod.Post, "/loans", """{"reservationId":"a\u0000b"}""");

        await CreateMemberTests.AssertValidationKeysAsync(response, ["reservationId"]);
    }

    [Theory]
    [InlineData("/tools?q=a%00b", "q")]
    [InlineData("/members?q=a%00b", "q")]
    public async Task A_query_value_that_cannot_be_stored_is_a_validation_error(string path, string key)
    {
        var response = await app.Admin().GetAsync(path);

        await CreateMemberTests.AssertValidationKeysAsync(response, [key]);
    }

    [Theory]
    [InlineData("/reservations?toolId=a%00b")]
    [InlineData("/reservations?memberId=a%01b")]
    [InlineData("/loans?memberId=a%00b")]
    [InlineData("/loans?toolId=caf%C3%A9")]
    public async Task An_id_filter_that_cannot_exist_gives_an_empty_list(string path)
    {
        // RES-10, LOAN-6: an ID in a filter that doesn't exist gives an empty list, not a 400.
        var response = await app.Admin().GetAsync(path);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Empty((await response.ReadJsonAsync()).GetProperty("items").EnumerateArray());
    }

    [Theory]
    [InlineData("/tools?cursor=AAAAAAAAAAAAAAAA%00")]
    [InlineData("/members?cursor=AAAAAAAAAAAAAAAA%00")]
    public async Task A_cursor_with_u0000_is_an_invalid_cursor(string path)
    {
        await (await app.Admin().GetAsync(path)).ShouldBeProblemAsync(400, "invalid-cursor");
    }

    [Fact]
    public async Task A_member_naming_a_member_id_with_an_unpaired_surrogate_is_forbidden()
    {
        var member = await app.CreateMemberAsync();
        var json = """{"toolId":"x","startDate":"2030-03-02","endDate":"2030-03-03","memberId":"\ud800"}""";

        await (await app.As(member).SendJsonAsync(HttpMethod.Post, "/reservations", json)).ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task A_member_patching_their_role_to_an_unpaired_surrogate_is_forbidden()
    {
        var member = await app.CreateMemberAsync();

        var response = await app.As(member).PatchJsonAsync($"/members/{member.Id}", """{"role":"\ud800"}""", member.ETag);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    public static TheoryData<string, string> BodyEndpoints() => new()
    {
        { "POST", "/members" }, { "POST", "/tools" }, { "POST", "/tools/import" }, { "POST", "/reservations" }, { "POST", "/loans" },
    };

    [Theory]
    [MemberData(nameof(BodyEndpoints))]
    public async Task A_property_name_with_an_unpaired_surrogate_is_a_validation_error(string method, string path)
    {
        // Long enough that looking up any real property name has to decode it.
        var json = """{"\ud800\ud800\ud800\ud800\ud800\ud800\ud800\ud800\ud800\ud800\ud800\ud800\ud800\ud800\ud800":1}""";

        var response = await app.Admin().SendJsonAsync(new HttpMethod(method), path, json);

        await response.ShouldBeProblemAsync(400, "validation");
    }

    [Fact]
    public async Task A_keyed_payment_whose_property_name_has_an_unpaired_surrogate_is_a_validation_error()
    {
        var member = await app.CreateMemberAsync();
        var json = """{"amountCents":5,"\udc00\udc00\udc00\udc00\udc00\udc00\udc00\udc00\udc00\udc00\udc00\udc00":1}""";

        var first = await app.As(_staff).PostKeyedAsync($"/members/{member.Id}/payments", json, "surrogate-name");
        var replay = await app.As(_staff).PostKeyedAsync($"/members/{member.Id}/payments", json, "surrogate-name");

        await first.ShouldBeProblemAsync(400, "validation");
        await replay.ShouldBeProblemAsync(400, "validation");
    }

    [Fact]
    public async Task Deeply_nested_json_is_still_json()
    {
        // Valid JSON at any depth: the unknown property is ignored (GEN-2), and a keyed retry replays (IDEM-2).
        var member = await app.CreateMemberAsync();
        var json = "{\"x\":" + new string('[', 200) + new string(']', 200) + ",\"amountCents\":5}";

        var first = await app.As(_staff).PostKeyedAsync($"/members/{member.Id}/payments", json, "deep");
        var replay = await app.As(_staff).PostKeyedAsync($"/members/{member.Id}/payments", json.Replace("{\"x\":", "{ \"x\" :"), "deep");

        Assert.True(201 == (int)first.StatusCode, await first.Content.ReadAsStringAsync());
        Assert.Equal(201, (int)replay.StatusCode);
        Assert.Equal(-5, await app.BalanceOfAsync(member.Id));
    }

    [Fact]
    public async Task A_keyed_request_whose_body_has_an_unpaired_surrogate_is_a_validation_error()
    {
        var response = await app.As(_staff).PostKeyedAsync("/loans", """{"reservationId":"\ud800"}""", "lone-surrogate");

        await CreateMemberTests.AssertValidationKeysAsync(response, ["reservationId"]);
        var replay = await app.As(_staff).PostKeyedAsync("/loans", """{"reservationId":"\ud800"}""", "lone-surrogate");
        Assert.Equal(400, (int)replay.StatusCode);
    }
}
