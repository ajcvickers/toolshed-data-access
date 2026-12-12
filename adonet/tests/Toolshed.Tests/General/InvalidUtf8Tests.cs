using System.Text;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.General;

/// <summary>GEN-7: JSON must be UTF-8 (RFC 8259), so a body with invalid UTF-8 is not valid JSON: 400, never 500.</summary>
public class InvalidUtf8Tests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private static byte[] BodyWithInvalidUtf8(string prefix, string suffix) =>
        [.. Encoding.UTF8.GetBytes(prefix), 0xFF, 0xFE, .. Encoding.UTF8.GetBytes(suffix)];

    [Fact]
    public async Task GEN7_invalid_utf8_inside_a_string_is_400_validation()
    {
        var body = BodyWithInvalidUtf8("""{"email":"a""", """@x.io","displayName":"x"}""");

        await Problem.AssertAsync(await Api.SendBytesAsync(HttpMethod.Post, "/members", ApiClient.AdminKey, body), 400, "validation");
    }

    [Fact]
    public async Task GEN7_invalid_utf8_with_an_idempotency_key_is_400_validation()
    {
        var (memberId, _) = await Api.CreateMemberAsync();
        var body = BodyWithInvalidUtf8("{\"amountCents\":5,\"note\":\"", "\"}");
        var headers = new Dictionary<string, string> { ["Idempotency-Key"] = "utf8" };

        var first = await Api.SendBytesAsync(HttpMethod.Post, $"/members/{memberId}/payments", ApiClient.AdminKey, body, headers);
        var replay = await Api.SendBytesAsync(HttpMethod.Post, $"/members/{memberId}/payments", ApiClient.AdminKey, body, headers);

        await Problem.AssertAsync(first, 400, "validation");
        await Problem.AssertAsync(replay, 400, "validation");
    }
}
