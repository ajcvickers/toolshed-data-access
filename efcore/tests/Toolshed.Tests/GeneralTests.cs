using System.Text.Json;
using Toolshed.Tests.Support;
using static Toolshed.Tests.Support.ApiHelpers;

namespace Toolshed.Tests;

/// <summary>General conventions (GEN-*): request bodies and JSON, routes and IDs, strings, response shape, concurrency.</summary>
public class GeneralTests(ApiFixture fixture) : ApiTest(fixture)
{
    [Fact]
    public async Task GEN_1_absurdly_deep_body_is_400_and_the_server_survives()
    {
        var body = "{\"x\":" + Nested(200_000) + "}";
        var r = await Api.Raw(HttpMethod.Post, "/members", body, Support.Api.AdminKey);
        Assert.Equal(400, r.Status);
        Assert.Equal("validation", r.ProblemType);
        Assert.Equal(200, (await Api.Get("/health", key: null)).Status);
    }

    [Fact]
    public async Task GEN_1_no_body_endpoints_ignore_body()
    {
        var m = await Api.NewMemberAsync();
        var reservationId = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", m.Key);
        Assert.Equal(200, (await Api.Raw(HttpMethod.Post, $"/reservations/{reservationId}/cancel", "{garbage", m.Key, contentType: "text/plain")).Status);
        Assert.Equal(200, (await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/api-key", "[1,2", ApiFixture.AdminKey)).Status);
        var t = await Api.NewToolAsync();
        Assert.Equal(204, (await Api.Raw(HttpMethod.Delete, $"/tools/{t.Id}", "nope", ApiFixture.AdminKey, ifMatch: t.ETag)).Status);
        Assert.Equal(204, (await Api.Raw(HttpMethod.Post, "/_test/reset", "{x", null)).Status);
    }

    [Fact]
    public async Task GEN_1_content_type_parameters_ignored()
    {
        var r = await Api.Raw(HttpMethod.Post, "/members", "{\"email\":\"ct@x\",\"displayName\":\"C\"}", ApiFixture.AdminKey,
            contentType: "application/json; charset=utf-8");
        Assert.Equal(201, r.Status);
    }

    [Fact]
    public async Task GEN_1_media_type_case_is_ignored()
    {
        // v0.10 C-15: type and subtype are compared without regard to letter case.
        var created = await Api.Raw(HttpMethod.Post, "/members", "{\"email\":\"case@x\",\"displayName\":\"C\"}", ApiFixture.AdminKey,
            contentType: "Application/JSON");
        Assert.Equal(201, created.Status);
        var etag = created.Headers.ETag!.Tag;
        var patched = await Api.Raw(HttpMethod.Patch, $"/members/{created.Str("id")}", "{\"displayName\":\"D\"}", ApiFixture.AdminKey,
            contentType: "APPLICATION/Merge-Patch+JSON; Charset=UTF-8", ifMatch: etag);
        Assert.Equal(200, patched.Status);
        Assert.Equal("D", patched.Str("displayName"));
    }

    [Fact]
    public async Task GEN_1_five_mib_body_accepted()
    {
        var padding = new string('p', 5 * 1024 * 1024);
        var body = "{\"padding\":\"" + padding + "\",\"tools\":[{\"assetTag\":\"BIG-0001\",\"name\":\"n\",\"category\":\"garden\",\"dailyFeeCents\":1,\"depositCents\":1}]}";
        var r = await Api.Raw(HttpMethod.Post, "/tools/import", body, ApiFixture.AdminKey);
        Assert.Equal(201, r.Status);
    }

    [Fact]
    public async Task GEN_1_body_over_the_8_MiB_limit_is_400_validation_and_creates_nothing()
    {
        var padding = new string('p', 9 * 1024 * 1024);
        var body = "{\"padding\":\"" + padding + "\",\"tools\":[{\"assetTag\":\"BIG-0002\",\"name\":\"n\",\"category\":\"garden\",\"dailyFeeCents\":1,\"depositCents\":1}]}";
        // Expect: 100-continue lets the client read the rejection instead of writing into a closed connection.
        var r = await Api.Raw(HttpMethod.Post, "/tools/import", body, ApiFixture.AdminKey, expectContinue: true);
        Assert.Equal(400, r.Status);
        Assert.Equal("validation", r.ProblemType);
        Assert.Equal(0, (await Api.Get("/tools")).Json.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task GEN_2_deeply_nested_ignored_property_is_accepted()
    {
        var body = "{\"x\":" + Nested(900) + ",\"email\":\"deep@x\",\"displayName\":\"D\"}";
        var r = await Api.Raw(HttpMethod.Post, "/members", body, Support.Api.AdminKey);
        Assert.Equal(201, r.Status);
    }

    [Theory]
    [InlineData("/tools/.")]
    [InlineData("/tools/..")]
    [InlineData("/tools/%2E")]
    [InlineData("/members/./me")]
    [InlineData("/tools/x/../..")]
    public async Task GEN_3_dot_segment_in_the_path_is_404_problem(string target)
    {
        var r = await Api.Get(target);
        Assert.Equal(404, r.Status);
        Assert.Equal("not-found", r.ProblemType);
    }

    public static TheoryData<string> OddIds => new()
    {
        new string('a', 1900),
        "a.b~c",
        Guid.NewGuid().ToString(),
        "x-_",
        "0",
        Uri.EscapeDataString("ü/../x"),
    };

    [Theory]
    [MemberData(nameof(OddIds))]
    public async Task GEN_3_odd_path_ids_are_404_everywhere(string id)
    {
        var requests = new List<Task<Resp>>
        {
            Api.Get($"/members/{id}"),
            Api.Patch($"/members/{id}", new { displayName = "x" }, ifMatch: "\"1\""),
            Api.Post($"/members/{id}/api-key"),
            Api.Pay(id, 5),
            Api.Get($"/members/{id}/statement?from=2026-03-01&to=2026-03-02"),
            Api.Get($"/tools/{id}"),
            Api.Patch($"/tools/{id}", new { name = "x" }, ifMatch: "\"1\""),
            Api.Delete($"/tools/{id}", ifMatch: "\"1\""),
            Api.Get($"/tools/{id}/availability?from=2026-03-01&to=2026-03-02"),
            Api.Get($"/reservations/{id}"),
            Api.Post($"/reservations/{id}/cancel"),
            Api.Get($"/loans/{id}"),
            Api.Return(id),
            Api.Post($"/ledger-entries/{id}/waive"),
        };
        foreach (var r in await Task.WhenAll(requests))
        {
            Assert.Equal(404, r.Status);
            Assert.Equal("not-found", r.ProblemType);
        }
    }

    [Fact]
    public async Task GEN_7_invalid_utf8_inside_a_string_is_validation()
    {
        var r = await Api.PostBytes("/members", WithInvalidUtf8("{\"email\":\"a", "@x.com\",\"displayName\":\"A\"}"));
        Assert.Equal(400, r.Status);
        Assert.Equal("validation", r.ProblemType);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("")]
    [InlineData("{\"a\":")]
    public async Task GEN_7_non_object_bodies(string raw)
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var loanId = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-03");
        var targets = new (HttpMethod Method, string Path, string? IfMatch)[]
        {
            (HttpMethod.Post, "/members", null),
            (HttpMethod.Post, "/tools", null),
            (HttpMethod.Post, "/tools/import", null),
            (HttpMethod.Post, "/reservations", null),
            (HttpMethod.Post, "/loans", null),
            (HttpMethod.Post, $"/members/{m.Id}/payments", null),
            (HttpMethod.Post, $"/loans/{loanId}/return", null),
            (HttpMethod.Patch, $"/members/{m.Id}", m.ETag),
            (HttpMethod.Patch, $"/tools/{t.Id}", t.ETag),
        };
        foreach (var (method, path, ifMatch) in targets)
        {
            var r = await Api.Raw(method, path, raw, ApiFixture.AdminKey, ifMatch: ifMatch);
            Assert.True(r.Status == 400, $"{method} {path} gave {r}");
            Assert.Equal("validation", r.ProblemType);
            Assert.Equal(System.Text.Json.JsonValueKind.Object, r.Json.GetProperty("errors").ValueKind);
        }
    }

    [Fact]
    public async Task GEN_7_all_invalid_inputs_reported()
    {
        var r = await Api.Post("/members", new { email = 5, displayName = (string?)null, role = "boss" });
        Assert.Equal(400, r.Status);
        Assert.Equal("validation", r.ProblemType);
        Assert.Equal(["displayName", "email", "role"], r.ErrorKeys);
    }

    [Fact]
    public async Task GEN_7_invalid_json_is_validation()
    {
        var r = await Api.Raw(HttpMethod.Post, "/members", "{oops", ApiFixture.AdminKey);
        Assert.Equal(400, r.Status);
        Assert.Equal("validation", r.ProblemType);
        Assert.Equal(System.Text.Json.JsonValueKind.Object, r.Json.GetProperty("errors").ValueKind);
    }

    [Fact]
    public async Task GEN_10_nul_in_string_inputs_is_validation_not_500()
    {
        var email = await Api.Post("/members", new { email = "a\u0000@x", displayName = "A" });
        Assert.Equal(["email"], email.ErrorKeys);
        var tool = await Api.Reserve("x\u0000", "2026-03-10", "2026-03-11");
        Assert.Equal(["toolId"], tool.ErrorKeys);
        var walkIn = await Api.Post("/loans", new { reservationId = "r\u0000" });
        Assert.Equal(["reservationId"], walkIn.ErrorKeys);
    }

    [Fact]
    public async Task GEN_10_nul_in_query_never_500()
    {
        Assert.Equal(["q"], (await Api.Get("/tools?q=%00")).ErrorKeys);
        Assert.Equal(["memberId"], (await Api.Get("/reservations?memberId=%00")).ErrorKeys);
    }

    [Theory]
    [InlineData("/nope.json")]
    [InlineData("/favicon.ico")]
    [InlineData("/tools/abc/x.y")]
    [InlineData("/members/me/v1.0")]
    public async Task GEN_14_unknown_route_with_dotted_last_segment_is_404_problem(string path)
    {
        var r = await Api.Get(path);
        Assert.Equal(404, r.Status);
        Assert.Equal("not-found", r.ProblemType);
    }

    [Fact]
    public async Task GEN_14_unknown_routes_404_with_auth()
    {
        Assert.Equal("not-found", (await Api.Get("/members/a/b/c")).ProblemType);
        Assert.Equal("not-found", (await Api.Post("/nothing", new { })).ProblemType);
    }

    [Fact]
    public async Task GEN_15_responses_have_all_properties()
    {
        var m = await Api.NewMemberAsync();
        var member = await Api.Get($"/members/{m.Id}");
        foreach (var p in new[] { "id", "email", "displayName", "role", "status", "balanceCents", "createdAt" })
            Assert.True(member.Json.TryGetProperty(p, out _), p);
        var reservation = await Api.Reserve((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", m.Key);
        Assert.True(reservation.Json.TryGetProperty("loanId", out _));
        var loan = await Api.Get($"/loans/{await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-03")}");
        foreach (var p in new[] { "reservationId", "returnedDate", "returnCondition" })
            Assert.True(loan.Json.TryGetProperty(p, out _), p);
    }

    [Fact]
    public async Task GEN_15_no_apiKey_outside_create_and_rotate()
    {
        var m = await Api.NewMemberAsync();
        Assert.DoesNotContain("apiKey", (await Api.Get($"/members/{m.Id}")).RawBody);
        Assert.DoesNotContain("apiKey", (await Api.Get("/members")).RawBody);
        Assert.DoesNotContain("apiKey", (await Api.Patch($"/members/{m.Id}", new { displayName = "Z" }, ifMatch: m.ETag)).RawBody);
    }

    [Fact]
    public async Task GEN_17_checkout_and_reservation_for_same_member_and_tool_never_500()
    {
        for (var i = 0; i < 25; i++)
        {
            await Api.ResetAsync();
            var m = await Api.NewMemberAsync();
            var t = await Api.NewToolAsync();
            var reservationId = await Api.ReserveOk(t.Id, "2026-03-01", "2026-03-03", m.Key);
            var results = await Task.WhenAll(
                Api.Post("/loans", new { reservationId }),
                Api.Reserve(t.Id, "2026-03-06", "2026-03-08", memberId: m.Id));
            Assert.All(results, r => Assert.True(r.Status < 500, r.ToString()));
        }
    }

    [Fact]
    public async Task GEN_17_late_return_and_walk_in_for_same_member_never_500()
    {
        for (var i = 0; i < 25; i++)
        {
            await Api.ResetAsync();
            var m = await Api.NewMemberAsync();
            var t = await Api.NewToolAsync();
            var loanId = await Api.WalkInOk(t.Id, m.Id, "2026-03-02");
            await Api.SetClockAsync("2026-03-04T10:00:00Z");
            var results = await Task.WhenAll(
                Api.Return(loanId),
                Api.Reserve(t.Id, "2026-03-10", "2026-03-11", memberId: m.Id));
            Assert.All(results, r => Assert.True(r.Status < 500, r.ToString()));
        }
    }

    [Fact]
    public async Task GEN_4_timestamps_are_whole_second_utc_and_dates_must_be_real_calendar_dates()
    {
        var member = await Api.Get("/members/me");
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$", member.Str("createdAt"));
        var tool = await Api.NewToolAsync();
        foreach (var date in new[] { "2026-02-30", "2026-3-10", "2026-03-10T00:00:00Z", "10/03/2026", "0000-03-10" })
            Assert.Equal(["startDate"], (await Api.Reserve(tool.Id, date, "2026-03-20")).ErrorKeys);
        Assert.Equal(201, (await Api.Reserve(tool.Id, "2026-03-10", "2026-03-11")).Status);
    }

    [Fact]
    public async Task GEN_5_money_is_integer_cents_and_exact()
    {
        var m = await Api.NewMemberAsync();
        var tool = await Api.NewToolAsync(new { dailyFeeCents = 100_000, depositCents = 1_000_000 });
        var loan = await Api.Get($"/loans/{await Api.WalkInOk(tool.Id, m.Id, "2026-03-15")}");
        Assert.Equal(JsonValueKind.Number, loan.Json.GetProperty("dailyFeeCents").ValueKind);
        Assert.Equal(1_000_000, loan.Long("depositCents"));
        Assert.Equal(1_400_000, await Api.BalanceAsync(m.Id)); // 14 days × 100000
        Assert.Equal(200, (await Api.Get("/tools?maxDailyFeeCents=9007199254740991")).Status);
        Assert.Equal(["maxDailyFeeCents"], (await Api.Get("/tools?maxDailyFeeCents=9007199254740992")).ErrorKeys);
    }

    [Fact]
    public async Task GEN_6_errors_are_problem_details_with_type_title_and_status()
    {
        foreach (var r in new[] { await Api.Get("/tools/nope"), await Api.Post("/tools", new { }), await Api.Get("/members/me", key: "bad") })
        {
            Assert.Equal("application/problem+json", r.MediaType);
            Assert.StartsWith("https://toolshed.example/problems/", r.Str("type"));
            Assert.False(string.IsNullOrEmpty(r.Str("title")));
            Assert.Equal(r.Status, r.Long("status"));
        }
        Assert.Equal(JsonValueKind.Object, (await Api.Post("/tools", new { })).Json.GetProperty("errors").ValueKind);
    }

    [Fact]
    public async Task GEN_9_filters_combine_with_and_repeated_values_with_or()
    {
        var a = await Api.NewMemberAsync();
        var b = await Api.NewMemberAsync();
        var returned = await Api.WalkInOk((await Api.NewToolAsync()).Id, a.Id, "2026-03-03");
        await Api.Return(returned);
        var active = await Api.WalkInOk((await Api.NewToolAsync()).Id, a.Id, "2026-03-03");
        await Api.WalkInOk((await Api.NewToolAsync()).Id, b.Id, "2026-03-03");

        static string[] Ids(Resp r) => r.Json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).Order().ToArray();
        Assert.Equal(new[] { returned, active }.Order().ToArray(), Ids(await Api.Get($"/loans?memberId={a.Id}&status=active&status=returned")));
        Assert.Equal([active], Ids(await Api.Get($"/loans?memberId={a.Id}&status=active")));
        Assert.Equal(["category"], (await Api.Get("/tools?category=garden&category=power-tools")).ErrorKeys); // not repeatable
    }

    [Fact]
    public async Task GEN_11_integers_are_integral_json_numbers_or_query_digits()
    {
        Assert.Equal(201, (await Api.Post("/tools", Tool("INT-0001", "300.0"))).Status);
        foreach (var value in new[] { "\"300\"", "300.5", "1e300", "-1", "true" })
            Assert.Equal(["dailyFeeCents"], (await Api.Post("/tools", Tool("INT-0002", value))).ErrorKeys);
        foreach (var value in new[] { "1.0", "+5", "1e2", "0x10", "" })
            Assert.Equal(["maxDailyFeeCents"], (await Api.Get("/tools?maxDailyFeeCents=" + Uri.EscapeDataString(value))).ErrorKeys);
        Assert.Equal(200, (await Api.Get("/tools?maxDailyFeeCents=-0")).Status); // an optional minus, then digits
    }

    private static JsonElement Tool(string assetTag, string dailyFeeJson) =>
        JsonDocument.Parse($$"""{"assetTag":"{{assetTag}}","name":"n","category":"garden","dailyFeeCents":{{dailyFeeJson}},"depositCents":0}""").RootElement;

    [Fact]
    public async Task GEN_12_query_booleans_are_true_or_false()
    {
        Assert.Equal(200, (await Api.Get("/loans?overdue=false")).Status);
        foreach (var value in new[] { "TRUE", "1", "yes", "" })
            Assert.Equal(["overdue"], (await Api.Get("/loans?overdue=" + value)).ErrorKeys);
    }

    [Fact]
    public async Task GEN_13_enum_values_are_case_sensitive()
    {
        Assert.Equal(["category"], (await Api.Post("/tools", new { assetTag = "ENU-0001", name = "n", category = "Garden", dailyFeeCents = 0, depositCents = 0 })).ErrorKeys);
        Assert.Equal(["category"], (await Api.Get("/tools?category=GARDEN")).ErrorKeys);
        Assert.Equal(["status"], (await Api.Get("/loans?status=Active")).ErrorKeys);
    }

    [Fact]
    public async Task GEN_16_query_strings_decode_utf8_ignore_unknowns_and_reject_repeats()
    {
        await Api.NewToolAsync(new { name = "Éclair saw" });
        Assert.Single((await Api.Get("/tools?q=%C3%A9clair")).Json.GetProperty("items").EnumerateArray());
        Assert.Equal(200, (await Api.Get("/tools?unknown=1&q=")).Status);
        Assert.Equal(["q"], (await Api.Get("/tools?q=&q=x")).ErrorKeys);
        Assert.Equal(["cursor"], (await Api.Get("/tools?cursor=&cursor=")).ErrorKeys);
        Assert.Equal(["memberId"], (await Api.Get("/loans?memberId=a&memberId=b")).ErrorKeys);
    }

    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement;

    // GEN-11: any JSON number with an integral value is accepted (exponent form, -0, a boundary written with .0).
    [Fact]
    public async Task GEN_11_integral_exponent_numbers_are_accepted()
    {
        var r = await Api.Post("/tools", Body("""{"assetTag":"EXP-0001","name":"n","category":"garden","dailyFeeCents":1e2,"depositCents":1E6}"""));
        Assert.True(r.Status == 201, r.ToString());
        Assert.Equal(100, r.Long("dailyFeeCents"));
        Assert.Equal(1_000_000, r.Long("depositCents"));
        var z = await Api.Post("/tools", Body("""{"assetTag":"EXP-0002","name":"n","category":"garden","dailyFeeCents":-0,"depositCents":100000.0e1}"""));
        Assert.True(z.Status == 201, z.ToString());
        Assert.Equal(0, z.Long("dailyFeeCents"));
        var b = await Api.Post("/tools", Body("""{"assetTag":"EXP-0003","name":"n","category":"garden","dailyFeeCents":100000.0,"depositCents":0.0}"""));
        Assert.True(b.Status == 201, b.ToString());
        Assert.Equal(["dailyFeeCents"], (await Api.Post("/tools", Body("""{"assetTag":"EXP-0004","name":"n","category":"garden","dailyFeeCents":1.00001e5,"depositCents":0}"""))).ErrorKeys);
        Assert.Equal(["dailyFeeCents"], (await Api.Post("/tools", Body("""{"assetTag":"EXP-0004","name":"n","category":"garden","dailyFeeCents":1.5e0,"depositCents":0}"""))).ErrorKeys);
    }

    // GEN-3: every server-generated id is at most 64 URL-safe characters.
    [Fact]
    public async Task GEN_3_every_generated_id_is_url_safe_and_at_most_64_characters()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        var res = await Api.ReserveOk(t.Id, "2026-03-05", "2026-03-06", memberId: m.Id);
        var loan = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-03");
        var pay = await Api.Pay(m.Id, 5);
        var admin = (await Api.Get("/members/me")).Str("id");
        foreach (var id in new[] { m.Id, t.Id, res, loan, pay.Str("id"), admin })
            Assert.Matches("^[A-Za-z0-9._~-]{1,64}$", id);
    }

    // GEN-4: date inputs are years 0001-9999, real Gregorian dates (leap years), ASCII digits only, nothing around them.
    [Fact]
    public async Task GEN_4_dates_are_real_gregorian_dates_from_0001_to_9999_in_ascii_digits()
    {
        var t = await Api.NewToolAsync();
        Assert.Equal(200, (await Api.Get("/tools?availableFrom=0001-01-01&availableTo=0001-01-02")).Status);
        Assert.Equal(200, (await Api.Get("/tools?availableFrom=9999-12-30&availableTo=9999-12-31")).Status);
        Assert.Equal(200, (await Api.Get("/tools?availableFrom=2024-02-29&availableTo=2024-03-01")).Status);
        Assert.Equal(200, (await Api.Get("/tools?availableFrom=2000-02-29&availableTo=2000-03-01")).Status);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=2100-02-29&availableTo=2100-03-01")).ErrorKeys);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=2026-02-29&availableTo=2026-03-01")).ErrorKeys);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=0000-12-31&availableTo=0001-01-02")).ErrorKeys);
        Assert.Equal(["availableTo"], (await Api.Get("/tools?availableFrom=9999-12-30&availableTo=10000-01-01")).ErrorKeys);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=" + Uri.EscapeDataString("２０２６-03-01") + "&availableTo=2026-03-02")).ErrorKeys);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=" + Uri.EscapeDataString("2026-03-01\n") + "&availableTo=2026-03-02")).ErrorKeys);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=" + Uri.EscapeDataString(" 2026-03-01") + "&availableTo=2026-03-02")).ErrorKeys);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=2026-13-01&availableTo=2026-03-02")).ErrorKeys);
        Assert.Equal(200, (await Api.Get($"/tools/{t.Id}/availability?from=0001-01-01&to=0001-03-31")).Status);
        Assert.Equal(200, (await Api.Get($"/tools/{t.Id}/availability?from=9999-10-02&to=9999-12-31")).Status);
        Assert.Equal(["to"], (await Api.Get($"/tools/{t.Id}/availability?from=9999-10-01&to=9999-12-31")).ErrorKeys);
    }

    // GEN-16: an empty value is validated like any other value, except for q and cursor.
    [Fact]
    public async Task GEN_16_empty_values_are_validated_except_q_and_cursor()
    {
        await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-05", "2026-03-06");
        await Api.WalkInOk((await Api.NewToolAsync()).Id, (await Api.NewMemberAsync()).Id, "2026-03-03");
        Assert.Equal(["role"], (await Api.Get("/members?role=")).ErrorKeys);
        Assert.Equal(["status"], (await Api.Get("/members?status=")).ErrorKeys);
        Assert.Equal(["role"], (await Api.Get("/members?role=staff&role=")).ErrorKeys);
        Assert.Equal(["status"], (await Api.Get("/reservations?status=")).ErrorKeys);
        Assert.Equal(["status"], (await Api.Get("/loans?status=")).ErrorKeys);
        Assert.Equal(["limit"], (await Api.Get("/loans?limit=")).ErrorKeys);
        var r = await Api.Get("/reservations?memberId=");
        Assert.Equal(200, r.Status);
        Assert.Empty(r.Items);
        Assert.Empty((await Api.Get("/reservations?toolId=")).Items);
        Assert.Empty((await Api.Get("/loans?memberId=")).Items);
        Assert.Empty((await Api.Get("/loans?toolId=")).Items);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=&availableTo=2026-03-05")).ErrorKeys);
        Assert.Equal(["from"], (await Api.Get($"/tools/{(await Api.NewToolAsync()).Id}/availability?from=&to=2026-03-05")).ErrorKeys);
        Assert.Equal(["from", "to"], (await Api.Get($"/tools/{(await Api.NewToolAsync()).Id}/availability?from=&to=")).ErrorKeys);
    }

    // GEN-1: successful responses are application/json on lists, gets, creates, patches and actions.
    [Fact]
    public async Task GEN_1_successful_responses_are_application_json()
    {
        var m = await Api.NewMemberAsync();
        var t = await Api.NewToolAsync();
        foreach (var r in new[]
                 {
                     await Api.Get("/members"), await Api.Get("/tools"), await Api.Get($"/tools/{t.Id}"),
                     await Api.Get($"/tools/{t.Id}/availability?from=2026-03-01&to=2026-03-02"),
                     await Api.Post("/tools", new { assetTag = "MT-0001", name = "n", category = "garden", dailyFeeCents = 0, depositCents = 0 }),
                     await Api.Patch($"/members/{m.Id}", new { displayName = "Q" }, ifMatch: m.ETag),
                     await Api.Post($"/members/{m.Id}/api-key"),
                 })
        {
            Assert.True(r.Status is 200 or 201, r.ToString());
            Assert.Equal("application/json", r.MediaType);
        }
        var rot = await Api.Post($"/members/{m.Id}/api-key");
        Assert.Equal(["apiKey"], rot.Json.EnumerateObject().Select(p => p.Name).Where(n => n == "apiKey"));
    }

    // GEN-7: a repeated non-repeatable parameter cannot be parsed, so no comparison rule uses it; a pair rule keys the missing one.
    [Fact]
    public async Task GEN_7_a_repeated_parameter_is_unparseable_so_no_pair_rule_uses_it()
    {
        Assert.Equal(["availableFrom", "availableTo"], (await Api.Get("/tools?availableFrom=2026-03-05&availableFrom=2026-03-06")).ErrorKeys);
        Assert.Equal(["availableFrom"], (await Api.Get("/tools?availableFrom=2026-03-05&availableFrom=2026-03-06&availableTo=2026-03-01")).ErrorKeys);
        Assert.Equal(["availableTo"], (await Api.Get("/tools?availableFrom=2026-03-05&availableTo=2026-03-01&availableTo=2026-03-09")).ErrorKeys);
        var t = await Api.NewToolAsync();
        Assert.Equal(["to"], (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-05&to=2026-03-01&to=2026-03-09")).ErrorKeys);
        Assert.Equal(["from"], (await Api.Get($"/tools/{t.Id}/availability?from=2026-03-05&from=2026-03-01&to=2026-03-02")).ErrorKeys);
        Assert.Equal(["availableTo"], (await Api.Get("/tools?availableFrom=2026-03-05&availableTo=2026-03-04")).ErrorKeys);
    }

    // GEN-10: patterns match the whole string, so a trailing newline does not match the tag pattern (body and query).
    [Fact]
    public async Task GEN_10_a_trailing_newline_does_not_match_the_tag_pattern()
    {
        Assert.Equal(["tags"], (await Api.Post("/tools", new { assetTag = "NL-0001", name = "n", category = "garden", dailyFeeCents = 0, depositCents = 0, tags = new[] { "a\n" } })).ErrorKeys);
        Assert.Equal(["tag"], (await Api.Get("/tools?tag=a%0A")).ErrorKeys);
        var r = await Api.Post("/tools", new { assetTag = "NL-0002", name = "n", category = "garden", dailyFeeCents = 0, depositCents = 0, tags = Enumerable.Range(0, 10).Select(i => new string((char)('a' + i), 30)).ToArray() });
        Assert.Equal(201, r.Status);
        Assert.Equal(200, (await Api.Get("/tools?tag=a&tag=a&condition=good&condition=good")).Status);
    }

    // GEN-1: PATCH media types with parameters; endpoints with no body (waive, DELETE /_test/clock) ignore the body.
    [Fact]
    public async Task GEN_1_patch_media_types_with_parameters_and_no_body_endpoints_ignore_the_body()
    {
        var t = await Api.NewToolAsync();
        var r = await Api.Raw(HttpMethod.Patch, $"/tools/{t.Id}", "{\"name\":\"Y\"}", ApiFixture.AdminKey,
            contentType: "application/merge-patch+json; charset=utf-8", ifMatch: t.ETag);
        Assert.Equal(200, r.Status);
        Assert.Equal("Y", r.Str("name"));
        var m = await Api.NewMemberAsync();
        var r2 = await Api.Raw(HttpMethod.Patch, $"/members/{m.Id}", "{\"displayName\":\"Y\"}", ApiFixture.AdminKey,
            contentType: "application/json; charset=utf-8", ifMatch: m.ETag);
        Assert.Equal(200, r2.Status);
        var tool = await Api.NewToolAsync();
        var loan = await Api.WalkInOk(tool.Id, m.Id, "2026-03-02");
        await Api.SetClockAsync("2026-03-04T10:00:00Z");
        await Api.Return(loan);
        var late = (await Api.EntriesAsync(m.Id)).Single(e => e.GetProperty("type").GetString() == "late-fee").GetProperty("id").GetString();
        Assert.Equal(201, (await Api.Raw(HttpMethod.Post, $"/ledger-entries/{late}/waive", "{garbage", ApiFixture.AdminKey, contentType: "text/plain")).Status);
        Assert.Equal(204, (await Api.Raw(HttpMethod.Delete, "/_test/clock", "zzz", null)).Status);
    }

    // GEN-2: read-only properties (apiKey, id, createdAt, balanceCents) in a member create are ignored.
    [Fact]
    public async Task GEN_2_read_only_member_properties_in_a_create_are_ignored()
    {
        var r = await Api.Post("/members", new { email = "k@k", displayName = "K", apiKey = "my-chosen-key-1234567890", id = "chosen", createdAt = "2000-01-01T00:00:00Z", balanceCents = 99 });
        Assert.Equal(201, r.Status);
        Assert.NotEqual("my-chosen-key-1234567890", r.Str("apiKey"));
        Assert.NotEqual("chosen", r.Str("id"));
        Assert.Equal("2026-03-01T10:00:00Z", r.Str("createdAt"));
        Assert.Equal(401, (await Api.Get("/members/me", key: "my-chosen-key-1234567890")).Status);
    }

    // GEN-10: case-insensitive means the simple lower-case mapping, also for non-ASCII letters whose simple and full mappings agree.
    [Fact]
    public async Task GEN_10_simple_lowercase_mapping_of_non_ascii_letters()
    {
        var kelvin = await Api.NewToolAsync(new { name = "Kelvin meter" }); // KELVIN SIGN -> k
        var ohm = await Api.NewToolAsync(new { name = "Ω tester" });        // OHM SIGN -> ω
        var sharp = await Api.NewToolAsync(new { name = "Straẞe" });        // ẞ -> ß
        var bar = await Api.NewToolAsync(new { name = "Ⱥ thing" });         // Ⱥ -> ⱥ (U+2C65)
        Assert.Equal([kelvin.Id], (await Api.Get("/tools?q=kelvin")).ItemIds);
        Assert.Equal([ohm.Id], (await Api.Get("/tools?q=" + Uri.EscapeDataString("ω t"))).ItemIds);
        Assert.Equal([sharp.Id], (await Api.Get("/tools?q=" + Uri.EscapeDataString("straße"))).ItemIds);
        Assert.Equal([bar.Id], (await Api.Get("/tools?q=" + Uri.EscapeDataString("ⱥ"))).ItemIds);
        Assert.Equal(201, (await Api.Post("/members", new { email = "K@x", displayName = "K" })).Status);
        Assert.Equal("duplicate-email", (await Api.Post("/members", new { email = "k@x", displayName = "K2" })).ProblemType);
    }

    // GEN-3: odd and percent-encoded path ids give 404 not-found.
    [Theory]
    [InlineData("%2F")]
    [InlineData("a%2Fb")]
    [InlineData("a%20b")]
    [InlineData("%E2%82%AC")]
    [InlineData("%FF")]
    [InlineData("%25")]
    [InlineData("~")]
    [InlineData("a;b")]
    public async Task GEN_3_percent_encoded_and_odd_path_ids_are_404(string id)
    {
        foreach (var path in new[] { $"/tools/{id}", $"/members/{id}", $"/loans/{id}", $"/reservations/{id}" })
        {
            var r = await Api.Get(path);
            Assert.True(r.Status == 404 && r.ProblemType == "not-found", $"{path}: {r}");
        }
    }

    // GEN-8: staff PATCHing another member without If-Match is forbidden (step 4 before 6) and a member gets 404;
    // a suspended member changing their own role is forbidden (step 4 before 5).
    [Fact]
    public async Task GEN_8_member_patch_forbidden_comes_before_precondition_and_suspension()
    {
        var s = await Api.NewMemberAsync("staff");
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Patch($"/members/{m.Id}", new { displayName = "x" }, key: s.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Patch($"/members/{other.Id}", new { displayName = "x" }, key: m.Key)).ProblemType);
        await Api.SuspendAsync(m.Id);
        Assert.Equal("forbidden", (await Api.Patch($"/members/{m.Id}", new { role = "staff" }, key: m.Key)).ProblemType);
        Assert.Equal("member-suspended", (await Api.Patch($"/members/{m.Id}", new { status = "suspended", displayName = 5 }, key: m.Key)).ProblemType);
    }

    // GEN-1: 5 MiB bodies are accepted on PATCH, on a create, and on endpoints that define no body.
    [Fact]
    public async Task GEN_1_five_mib_bodies_on_patch_create_and_no_body_endpoints()
    {
        var pad = new string('p', 5 * 1024 * 1024);
        var t = await Api.NewToolAsync();
        var r = await Api.Raw(HttpMethod.Patch, $"/tools/{t.Id}", "{\"pad\":\"" + pad + "\",\"name\":\"Big\"}", ApiFixture.AdminKey, ifMatch: t.ETag);
        Assert.Equal(200, r.Status);
        var m = await Api.NewMemberAsync();
        Assert.Equal(201, (await Api.Raw(HttpMethod.Post, "/members", "{\"pad\":\"" + pad + "\",\"email\":\"big@x\",\"displayName\":\"B\"}", ApiFixture.AdminKey)).Status);
        Assert.Equal(200, (await Api.Raw(HttpMethod.Post, $"/members/{m.Id}/api-key", pad, ApiFixture.AdminKey, contentType: "text/plain")).Status);
        Assert.Equal(204, (await Api.Raw(HttpMethod.Delete, $"/tools/{t.Id}", pad, ApiFixture.AdminKey, ifMatch: r.ETag)).Status);
    }

    // GEN-6: every kind of error is application/problem+json with the response status in the body.
    [Fact]
    public async Task GEN_6_problem_media_type_and_status_on_every_error_kind()
    {
        var t = await Api.NewToolAsync();
        foreach (var r in new[]
                 {
                     await Api.Get("/no/such/route"), await Api.Patch($"/tools/{t.Id}", new { name = "x" }),
                     await Api.Patch($"/tools/{t.Id}", new { name = "x" }, ifMatch: "\"zz\""), await Api.Get("/members/me", key: null),
                     await Api.Get("/tools?cursor=aaaaaaaaaaaaaaaaaaaaaaaa"), await Api.Get("/tools?limit=0"),
                     await Api.Post("/tools", new { assetTag = t.AssetTag, name = "n", category = "garden", dailyFeeCents = 0, depositCents = 0 }),
                 })
        {
            Assert.Equal("application/problem+json", r.MediaType);
            Assert.Equal(r.Status, r.Long("status"));
        }
    }
}
