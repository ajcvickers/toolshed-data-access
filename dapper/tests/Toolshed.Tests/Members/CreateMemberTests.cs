using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Members;

public class CreateMemberTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private static string UniqueEmail(string local = "pat") => $"{local}-{Guid.NewGuid():N}@Example.com";

    [Fact]
    public async Task Admin_creates_a_member_with_key_etag_and_location()
    {
        var email = UniqueEmail();

        var response = await app.Admin().PostAsJsonAsync("/members", new { email, displayName = "  Pat  " });

        Assert.Equal(201, (int)response.StatusCode);
        var member = await response.ReadJsonAsync();
        var id = member.GetProperty("id").GetString()!;
        Assert.Equal($"/members/{id}", response.Headers.Location?.OriginalString);
        Assert.Matches("^\"[^\"]*\"$", response.Headers.ETag!.Tag);
        Assert.False(response.Headers.ETag.IsWeak);
        Assert.Equal(email, member.GetProperty("email").GetString());
        Assert.Equal("Pat", member.GetProperty("displayName").GetString());
        Assert.Equal("member", member.GetProperty("role").GetString());
        Assert.Equal("active", member.GetProperty("status").GetString());
        Assert.Equal(0, member.GetProperty("balanceCents").GetInt64());
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", member.GetProperty("createdAt").GetString());
        Assert.Matches("^[A-Za-z0-9._~-]{16,128}$", member.GetProperty("apiKey").GetString());
    }

    [Fact]
    public async Task The_new_key_authenticates_and_is_never_returned_again()
    {
        var created = await app.CreateMemberAsync();

        var me = await app.As(created).GetAsync("/members/me");

        Assert.Equal(200, (int)me.StatusCode);
        Assert.Equal(created.ETag, me.Headers.ETag!.Tag);
        var body = await me.ReadJsonAsync();
        Assert.Equal(created.Id, body.GetProperty("id").GetString());
        Assert.False(body.TryGetProperty("apiKey", out _));
    }

    [Theory]
    [InlineData("null", "member")]
    [InlineData("\"member\"", "member")]
    [InlineData("\"staff\"", "staff")]
    [InlineData("\"admin\"", "admin")]
    public async Task Role_defaults_to_member(string roleJson, string expected)
    {
        var response = await app.Admin().SendJsonAsync(HttpMethod.Post, "/members",
            $$"""{"email":"{{UniqueEmail()}}","displayName":"Pat","role":{{roleJson}}}""");

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(expected, (await response.ReadJsonAsync()).GetProperty("role").GetString());
    }

    [Fact]
    public async Task Status_is_read_only_on_create()
    {
        var response = await app.Admin().PostAsJsonAsync("/members",
            new { email = UniqueEmail(), displayName = "Pat", status = "suspended", id = "mine", balanceCents = 5 });

        Assert.Equal(201, (int)response.StatusCode);
        var member = await response.ReadJsonAsync();
        Assert.Equal("active", member.GetProperty("status").GetString());
        Assert.NotEqual("mine", member.GetProperty("id").GetString());
        Assert.Equal(0, member.GetProperty("balanceCents").GetInt64());
    }

    /// <summary>MEM-2 (stage-1 v0.10, C-19): its rules are the whole of the email validation; stored and returned as given.</summary>
    [Theory]
    [InlineData("x@b")]
    [InlineData("x@localhost")]
    [InlineData("a..b@example.com")]
    [InlineData("x y@example.com")]
    [InlineData(" x@b ")]
    [InlineData(".x.@-")]
    [InlineData("jürgen@exämple.de")]
    [InlineData("用户@例子.广告")]
    [InlineData("😀@😀")]
    public async Task Any_email_that_meets_the_rules_is_accepted_as_given(string email)
    {
        var response = await app.Admin().PostAsJsonAsync("/members", new { email, displayName = "Pat" });

        Assert.True(201 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal(email, (await response.ReadJsonAsync()).GetProperty("email").GetString());
    }

    /// <summary>GEN-1 (stage-1 v0.10, C-15): media types are compared without regard to the letter case of type and subtype.</summary>
    [Theory]
    [InlineData("Application/JSON")]
    [InlineData("APPLICATION/JSON; Charset=UTF-8")]
    public async Task A_body_is_accepted_with_any_letter_case_of_its_media_type(string mediaType)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/members")
        {
            Content = new StringContent($$"""{"email":"{{UniqueEmail()}}","displayName":"Pat"}""", System.Text.Encoding.UTF8),
        };
        request.Content.Headers.Remove("Content-Type");
        request.Content.Headers.TryAddWithoutValidation("Content-Type", mediaType);

        var response = await app.Admin().SendAsync(request);

        Assert.True(201 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal(mediaType, request.Content.Headers.GetValues("Content-Type").Single());
    }

    /// <summary>MEM-2: uniqueness ignores letter case beyond ASCII too (GEN-10's simple case mapping).</summary>
    [Theory]
    [InlineData("ÄBC@Exämple.de", "äbc@exämple.de")]
    [InlineData("ΣΑ@b", "σα@B")]
    [InlineData("𐐀x@b", "𐐨X@B")]
    public async Task Non_ascii_email_differing_only_in_case_is_a_duplicate(string first, string second)
    {
        var suffix = Guid.NewGuid().ToString("N");
        await app.CreateMemberAsync(email: first + suffix);

        var response = await app.Admin().PostAsJsonAsync("/members", new { email = second + suffix, displayName = "Other" });

        await response.ShouldBeProblemAsync(409, "duplicate-email");
    }

    [Fact]
    public async Task Email_differing_only_in_case_is_a_duplicate()
    {
        var email = UniqueEmail("Dup");
        await app.CreateMemberAsync(email: email);

        var response = await app.Admin().PostAsJsonAsync("/members",
            new { email = email.ToUpperInvariant(), displayName = "Other" });

        await response.ShouldBeProblemAsync(409, "duplicate-email");
    }

    [Theory]
    [InlineData("{}", "email,displayName")]
    [InlineData("""{"email":null,"displayName":null}""", "email,displayName")]
    [InlineData("""{"email":"a","displayName":"Pat"}""", "email")]
    [InlineData("""{"email":"@b","displayName":"Pat"}""", "email")]
    [InlineData("""{"email":"a@","displayName":"Pat"}""", "email")]
    [InlineData("""{"email":"a@b@c","displayName":"Pat"}""", "email")]
    [InlineData("""{"email":"","displayName":"Pat"}""", "email")]
    [InlineData("""{"email":5,"displayName":"Pat"}""", "email")]
    [InlineData("""{"email":"x@y.z","displayName":"   "}""", "displayName")]
    [InlineData("""{"email":"x@y.z","displayName":""}""", "displayName")]
    [InlineData("""{"email":"x@y.z","displayName":7}""", "displayName")]
    [InlineData("""{"email":"x@y.z","displayName":"Pat","role":"Admin"}""", "role")]
    [InlineData("""{"email":"x@y.z","displayName":"Pat","role":"owner"}""", "role")]
    [InlineData("""{"email":"x@y.z","displayName":"Pat","role":1}""", "role")]
    [InlineData("""{"email":"a","displayName":" ","role":""}""", "email,displayName,role")]
    public async Task Invalid_input_is_keyed_exactly(string body, string keys)
    {
        var response = await app.Admin().SendJsonAsync(HttpMethod.Post, "/members", body);

        await AssertValidationKeysAsync(response, keys.Split(','));
    }

    [Fact]
    public async Task Overlong_email_and_display_name_are_rejected()
    {
        var response = await app.Admin().PostAsJsonAsync("/members",
            new { email = new string('a', 250) + "@b.cd", displayName = new string('n', 101) });

        await AssertValidationKeysAsync(response, ["email", "displayName"]);
    }

    [Fact]
    public async Task Limits_are_counted_in_code_points_after_trimming()
    {
        var email = Guid.NewGuid().ToString("N") + new string('a', 217) + "@b.cd"; // 254 code points
        var displayName = " " + string.Concat(Enumerable.Repeat("😀", 100)) + " ";

        var response = await app.Admin().PostAsJsonAsync("/members", new { email, displayName });

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(displayName.Trim(), (await response.ReadJsonAsync()).GetProperty("displayName").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"email\":")]
    public async Task A_body_that_is_not_a_json_object_is_a_validation_error(string body)
    {
        var response = await app.Admin().SendJsonAsync(HttpMethod.Post, "/members", body);

        var problem = await response.ShouldBeProblemAsync(400, "validation");
        Assert.Equal(JsonValueKind.Object, problem.GetProperty("errors").ValueKind);
    }

    [Theory]
    [InlineData("staff")]
    [InlineData("member")]
    public async Task Non_admins_are_forbidden_even_with_an_invalid_body(string role)
    {
        var caller = await app.CreateMemberAsync(role);

        var response = await app.As(caller).SendJsonAsync(HttpMethod.Post, "/members", "{}");

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Anonymous_create_is_unauthenticated()
    {
        var response = await app.Anonymous().PostAsJsonAsync("/members", new { email = UniqueEmail(), displayName = "Pat" });

        await response.ShouldBeProblemAsync(401, "unauthenticated");
    }

    internal static async Task AssertValidationKeysAsync(HttpResponseMessage response, IEnumerable<string> keys)
    {
        var problem = await response.ShouldBeProblemAsync(400, "validation");
        var actual = problem.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal);
        Assert.Equal(keys.Order(StringComparer.Ordinal), actual);
        foreach (var property in problem.GetProperty("errors").EnumerateObject())
        {
            Assert.NotEmpty(property.Value.EnumerateArray());
        }
    }
}
