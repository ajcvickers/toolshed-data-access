using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Unit;

public class QueryReaderTests
{
    private static (QueryReader Reader, ValidationErrors Errors) Read(string query)
    {
        var errors = new ValidationErrors();
        return (new QueryReader(new QueryCollection(QueryHelpers.ParseQuery(query)), errors), errors);
    }

    [Fact]
    public void GEN16_repeated_non_repeatable_parameter_is_keyed_even_if_empty()
    {
        var (r, e) = Read("?q=&q=x");

        Assert.Null(r.Text("q"));
        Assert.Equal(["q"], e.ToDictionary().Keys);
    }

    [Fact]
    public void GEN16_empty_q_and_cursor_are_absent()
    {
        var (r, e) = Read("?q=&cursor=");

        Assert.Null(r.Text("q"));
        Assert.Null(r.Cursor());
        Assert.False(e.Any);
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=101")]
    [InlineData("?limit=abc")]
    [InlineData("?limit=1.0")]
    [InlineData("?limit=")]
    [InlineData("?limit=5&limit=5")]
    public void PAGE1_invalid_limit_is_keyed_limit(string query)
    {
        var (r, e) = Read(query);

        r.Limit();

        Assert.Equal(["limit"], e.ToDictionary().Keys);
    }

    [Fact]
    public void PAGE1_limit_defaults_to_20()
    {
        var (r, _) = Read("");
        Assert.Equal(20, r.Limit());
    }

    [Theory]
    [InlineData("?b=true", true)]
    [InlineData("?b=false", false)]
    public void GEN12_booleans(string query, bool expected) => Assert.Equal(expected, Read(query).Reader.Boolean("b"));

    [Theory]
    [InlineData("?b=TRUE")]
    [InlineData("?b=1")]
    [InlineData("?b=")]
    public void GEN12_other_boolean_values_are_keyed(string query)
    {
        var (r, e) = Read(query);
        Assert.Null(r.Boolean("b"));
        Assert.Equal(["b"], e.ToDictionary().Keys);
    }

    [Theory]
    [InlineData("?n=05", 5)]
    [InlineData("?n=-0", 0)]
    public void GEN11_query_integers(string query, long expected) =>
        Assert.Equal(expected, Read(query).Reader.Integer("n", 0, long.MaxValue));

    [Theory]
    [InlineData("?n=+5")]
    [InlineData("?n=1e3")]
    [InlineData("?n=99999999999999999999999")]
    [InlineData("?n=-1")]
    public void GEN11_invalid_query_integers_are_keyed(string query)
    {
        var (r, e) = Read(query);
        Assert.Null(r.Integer("n", 0, 9007199254740991));
        Assert.Equal(["n"], e.ToDictionary().Keys);
    }

    [Fact]
    public void GEN13_repeatable_enum_validates_every_value()
    {
        var (r, e) = Read("?status=active&status=bogus");

        r.RepeatableEnum("status", ["active", "suspended"]);

        Assert.Equal(["status"], e.ToDictionary().Keys);
    }
}
