using System.Text;
using Microsoft.AspNetCore.Http;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Unit;

public class CanonicalJsonTests
{
    private static async Task<string> FingerprintAsync(string body, string method = "POST", string path = "/loans")
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        return CanonicalJson.Fingerprint(method, path, await RequestBody.ReadAsync(context.Request));
    }

    [Fact]
    public async Task IDEM2_property_order_whitespace_and_number_format_do_not_matter() =>
        Assert.Equal(
            await FingerprintAsync("""{"b":1,"a":[300.0,{"y":null,"x":"s"}]}"""),
            await FingerprintAsync("""{ "a" : [ 3e2, {"x":"s", "y":null} ], "b": 1.0 }"""));

    [Theory]
    [InlineData("""{"a":1}""", """{"a":"1"}""")]
    [InlineData("""{"a":1}""", """{"a":1,"b":null}""")]
    [InlineData("""{"a":[1,2]}""", """{"a":[2,1]}""")]
    [InlineData("""{"a":true}""", """{"a":"true"}""")]
    [InlineData("not json", "not  json")]
    public async Task IDEM2_different_values_differ(string a, string b) =>
        Assert.NotEqual(await FingerprintAsync(a), await FingerprintAsync(b));

    [Fact]
    public async Task IDEM2_invalid_json_compares_by_bytes() =>
        Assert.Equal(await FingerprintAsync("{oops"), await FingerprintAsync("{oops"));

    [Fact]
    public async Task IDEM2_method_and_path_are_part_of_the_fingerprint()
    {
        Assert.NotEqual(await FingerprintAsync("{}", path: "/members/a/payments"), await FingerprintAsync("{}", path: "/members/b/payments"));
        Assert.NotEqual(await FingerprintAsync("{}", method: "POST"), await FingerprintAsync("{}", method: "PUT"));
    }
}
