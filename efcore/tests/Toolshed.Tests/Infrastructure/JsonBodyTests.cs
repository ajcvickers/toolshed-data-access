using System.Text.Json;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Infrastructure;

public class JsonBodyTests
{
    private const long MaxSafe = 9007199254740991;

    private static JsonBody Body(string json) => JsonBody.Parse(System.Text.Encoding.UTF8.GetBytes(json));

    [Theory]
    [InlineData("300", 300)]
    [InlineData("300.0", 300)]
    [InlineData("3e2", 300)]
    [InlineData("-0", 0)]
    public void Integer_accepts_integral_numbers(string literal, long expected)
    {
        var errors = new Errors();
        var n = Body($"{{\"n\":{literal}}}").Integer("n", errors, -10, MaxSafe);
        Assert.True(n.Ok);
        Assert.Equal(expected, n.Value);
        Assert.False(errors.Any);
    }

    [Theory]
    [InlineData("300.5")]
    [InlineData("\"300\"")]
    [InlineData("true")]
    [InlineData("[1]")]
    public void Integer_rejects_fraction_and_wrong_type(string literal)
    {
        var errors = new Errors();
        var n = Body($"{{\"n\":{literal}}}").Integer("n", errors, 0, MaxSafe);
        Assert.Equal(Presence.Invalid, n.Presence);
        Assert.True(errors.Has("n"));
    }

    [Theory]
    [InlineData("1e299")]
    [InlineData("-1e299")]
    [InlineData("9007199254740992")]
    [InlineData("-1")]
    public void Integer_out_of_range_is_error_not_exception(string literal)
    {
        var errors = new Errors();
        var n = Body($"{{\"n\":{literal}}}").Integer("n", errors, 0, MaxSafe);
        Assert.False(n.Ok);
        Assert.True(errors.Has("n"));
    }

    [Fact]
    public void Null_and_absent_are_distinguished()
    {
        var errors = new Errors();
        var body = Body("{\"a\":null}");
        Assert.Equal(Presence.Null, body.String("a", errors).Presence);
        Assert.Equal(Presence.Absent, body.String("b", errors).Presence);
        Assert.True(body.String("a", errors).Missing);
        Assert.False(errors.Any);
    }

    [Fact]
    public void String_wrong_type_is_keyed_by_given_key()
    {
        var errors = new Errors();
        var s = Body("{\"name\":5}").String("name", errors, key: "tools[0].name");
        Assert.Equal(Presence.Invalid, s.Presence);
        Assert.Equal(["tools[0].name"], errors.ToDictionary().Keys);
    }

    [Fact]
    public void Date_reads_valid_and_rejects_invalid()
    {
        var errors = new Errors();
        var body = Body("{\"a\":\"2028-02-29\",\"b\":\"2026-02-29\",\"c\":20260101}");
        Assert.Equal(new DateOnly(2028, 2, 29), body.Date("a", errors).Value);
        Assert.False(body.Date("b", errors).Ok);
        Assert.False(body.Date("c", errors).Ok);
        Assert.Equal(["b", "c"], errors.ToDictionary().Keys.Order());
    }

    [Fact]
    public void Enum_is_case_sensitive()
    {
        var errors = new Errors();
        var body = Body("{\"r\":\"Member\",\"s\":\"member\",\"c\":\"hand-tools\"}");
        Assert.False(body.Enum<Role>("r", errors).Ok);
        Assert.Equal(Role.Member, body.Enum<Role>("s", errors).Value);
        Assert.Equal(ToolCategory.HandTools, body.Enum<ToolCategory>("c", errors).Value);
        Assert.Equal(["r"], errors.ToDictionary().Keys);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("")]
    [InlineData("{bad")]
    [InlineData("{\"a\":1} x")]
    public void Non_object_body_is_not_object(string raw)
    {
        Assert.False(Body(raw).IsObject);
    }

    [Fact]
    public void Array_reads_elements()
    {
        var errors = new Errors();
        var a = Body("{\"t\":[1,\"x\"],\"u\":\"no\"}");
        Assert.Equal(2, a.Array("t", errors).Value.Length);
        Assert.False(a.Array("u", errors).Ok);
        Assert.True(errors.Has("u"));
    }

    [Fact]
    public void RequireIfMissing_adds_error_for_null_or_absent()
    {
        var errors = new Errors();
        var body = Body("{\"a\":null,\"b\":\"x\"}");
        errors.RequireIfMissing("a", body.String("a", errors));
        errors.RequireIfMissing("b", body.String("b", errors));
        errors.RequireIfMissing("c", body.String("c", errors));
        Assert.Equal(["a", "c"], errors.ToDictionary().Keys.Order());
    }

    [Theory]
    [InlineData("2026-02-29")]
    [InlineData("2026-2-01")]
    [InlineData("0000-01-01")]
    [InlineData("2026-01-01\n")]
    [InlineData("2026-01-01T00:00:00Z")]
    [InlineData("２０２６-01-01")]
    public void Date_rejects(string s) => Assert.False(Dates.TryParse(s, out _));

    [Fact]
    public void Date_accepts_leap_day() => Assert.True(Dates.TryParse("2028-02-29", out _));

    [Fact]
    public void Date_accepts_extremes()
    {
        Assert.True(Dates.TryParse("0001-01-01", out _));
        Assert.True(Dates.TryParse("9999-12-31", out _));
    }
}
