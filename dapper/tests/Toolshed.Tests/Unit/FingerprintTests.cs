using System.Text;
using Toolshed.Infrastructure.Idempotency;

namespace Toolshed.Tests.Unit;

/// <summary>IDEM-2: what counts as the same request.</summary>
public class FingerprintTests
{
    private static byte[] Of(string body, string method = "POST", string path = "/loans") =>
        Fingerprint.Compute(method, path, Encoding.UTF8.GetBytes(body));

    [Theory]
    [InlineData("""{"a":1,"b":[1,{"c":"x","d":null}]}""", """ { "b" : [ 1 , { "d":null, "c":"x" } ] , "a" : 1 } """)]
    [InlineData("""{"amountCents":300}""", """{"amountCents":300.0}""")]
    [InlineData("""{"amountCents":300}""", """{"amountCents":3e2}""")]
    [InlineData("""{"x":"é"}""", """{"x":"\u00e9"}""")]
    [InlineData("""{"amountCents":0}""", """{"amountCents":-0}""")]
    [InlineData("""{"amountCents":0}""", """{"amountCents":-0.0e5}""")]
    public void Equivalent_json_bodies_have_the_same_fingerprint(string first, string second)
    {
        Assert.Equal(Of(first), Of(second));
    }

    [Theory]
    [InlineData("""{"amountCents":300}""", """{"amountCents":301}""")]
    [InlineData("""{"amountCents":300}""", """{"amountCents":"300"}""")]
    [InlineData("""{"amountCents":300}""", """{"amountCents":300,"note":"ignored"}""")]
    [InlineData("""{"a":[1,2]}""", """{"a":[2,1]}""")]
    [InlineData("not json", "not json ")]
    [InlineData("{}", "")]
    public void Different_bodies_have_different_fingerprints(string first, string second)
    {
        Assert.NotEqual(Of(first), Of(second));
    }

    [Fact]
    public void Method_and_path_are_part_of_the_fingerprint()
    {
        Assert.NotEqual(Of("{}", path: "/members/a/payments"), Of("{}", path: "/members/b/payments"));
        Assert.NotEqual(Of("{}", method: "POST"), Of("{}", method: "PUT"));
    }

    [Fact]
    public void Invalid_json_is_compared_by_its_bytes()
    {
        Assert.Equal(Of("{ broken"), Of("{ broken"));
        Assert.NotEqual(Of("{ broken"), Of("{broken"));
    }

    [Fact]
    public void A_body_with_an_unpaired_surrogate_is_compared_by_its_bytes()
    {
        var lone = Of("""{"x":"\ud800"}""");

        Assert.Equal(lone, Of("""{"x":"\ud800"}"""));
        Assert.NotEqual(lone, Of("""{"x":"\udc00"}"""));
        Assert.NotEqual(lone, Of("""{ "x":"\ud800"}"""));
    }
}
