using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Unit;

public class JsonNumberTests
{
    [Theory]
    [InlineData("300", IntegerParse.Ok, 300)]
    [InlineData("300.0", IntegerParse.Ok, 300)]
    [InlineData("3e2", IntegerParse.Ok, 300)]
    [InlineData("3.00E+2", IntegerParse.Ok, 300)]
    [InlineData("-0", IntegerParse.Ok, 0)]
    [InlineData("0.000", IntegerParse.Ok, 0)]
    [InlineData("-42", IntegerParse.Ok, -42)]
    [InlineData("1.5", IntegerParse.NotInteger, 0)]
    [InlineData("1e-30", IntegerParse.NotInteger, 0)]
    [InlineData("1234.5e1", IntegerParse.Ok, 12345)]
    [InlineData("1e299", IntegerParse.OutOfRange, 0)]
    [InlineData("-1e299", IntegerParse.OutOfRange, 0)]
    [InlineData("9007199254740992", IntegerParse.OutOfRange, 0)]
    [InlineData("9007199254740991", IntegerParse.Ok, 9007199254740991)]
    [InlineData("-9007199254740991", IntegerParse.Ok, -9007199254740991)]
    [InlineData("1e99999999999", IntegerParse.OutOfRange, 0)]
    public void GEN11_integer_parsing(string raw, IntegerParse expected, long value)
    {
        var result = JsonNumber.ParseInteger(raw, out var parsed);

        Assert.Equal(expected, result);
        if (expected == IntegerParse.Ok) Assert.Equal(value, parsed);
    }

    [Theory]
    [InlineData("300", "3.00e2")]
    [InlineData("300", "300.0")]
    [InlineData("0", "-0.0")]
    [InlineData("0.5", "5e-1")]
    public void IDEM2_canonical_numbers_compare_by_value(string a, string b) =>
        Assert.Equal(JsonNumber.Canonical(a), JsonNumber.Canonical(b));

    [Fact]
    public void IDEM2_canonical_distinguishes_different_values() =>
        Assert.NotEqual(JsonNumber.Canonical("300"), JsonNumber.Canonical("30"));
}
