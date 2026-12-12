using System.Text.Json;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Infrastructure;

public class CanonicalJsonTests
{
    private static string Write(string json) => CanonicalJson.Write(JsonDocument.Parse(json).RootElement);

    [Theory]
    [InlineData("300", "3e2")]
    [InlineData("300.0", "3e2")]
    [InlineData("3e2", "3e2")]
    [InlineData("3.00E+2", "3e2")]
    [InlineData("0.10", "1e-1")]
    [InlineData("-0", "0")]
    [InlineData("0.0", "0")]
    [InlineData("-12.5", "-125e-1")]
    [InlineData("1e400", "1e400")]
    public void Number_normalizes_exactly(string literal, string expected) =>
        Assert.Equal(expected, CanonicalJson.Number(literal));

    [Fact]
    public void Property_order_and_whitespace_ignored() =>
        Assert.Equal(Write("{\"b\":1, \"a\":[1.0, {\"y\":null,\"x\":true}]}"), Write("{\"a\":[1,{\"x\":true,\"y\":null}],\"b\":1}"));

    [Fact]
    public void Different_values_differ()
    {
        Assert.NotEqual(Write("{\"a\":1}"), Write("{\"a\":\"1\"}"));
        Assert.NotEqual(Write("{\"a\":[1,2]}"), Write("{\"a\":[2,1]}"));
        Assert.NotEqual(Write("{\"a\":1}"), Write("{\"a\":1,\"b\":null}"));
    }

    [Fact]
    public void Strings_escape_equivalently() =>
        Assert.Equal(Write("{\"a\":\"\\u00e9\"}"), Write("{\"a\":\"é\"}"));
}
