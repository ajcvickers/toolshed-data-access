using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Toolshed.Infrastructure.Json;
using Toolshed.Infrastructure.Paging;

namespace Toolshed.Tests.Unit;

public class QueryReaderTests
{
    private static readonly string[] Roles = ["member", "staff", "admin"];

    private static (QueryReader Reader, ValidationErrors Errors) ReaderFor(string queryString)
    {
        var errors = new ValidationErrors();
        return (new QueryReader(new QueryCollection(QueryHelpers.ParseQuery(queryString)), errors), errors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?q=")]
    [InlineData("?other=1")]
    public void Empty_or_missing_text_is_absent(string queryString)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(FieldState.Absent, reader.Text("q").State);
        Assert.False(errors.Any);
    }

    [Fact]
    public void Text_is_percent_decoded_and_not_trimmed()
    {
        var (reader, _) = ReaderFor("?q=%20a%25_%2B%27");

        Assert.Equal(" a%_+'", reader.Text("q").Value);
    }

    [Theory]
    [InlineData("?q=&q=x")]
    [InlineData("?q=x&q=x")]
    public void Repeated_text_is_invalid(string queryString)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(FieldState.Invalid, reader.Text("q").State);
        Assert.True(errors.Has("q"));
    }

    [Fact]
    public void Enum_set_is_distinct_and_ordinally_sorted()
    {
        var (reader, errors) = ReaderFor("?role=staff&role=member&role=staff");

        var roles = reader.EnumSet("role", Roles);

        Assert.Equal(["member", "staff"], roles.Value);
        Assert.False(errors.Any);
    }

    [Theory]
    [InlineData("?role=")]
    [InlineData("?role=Admin")]
    [InlineData("?role=staff&role=owner")]
    public void Enum_set_rejects_any_unknown_value(string queryString)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(FieldState.Invalid, reader.EnumSet("role", Roles).State);
        Assert.True(errors.Has("role"));
    }

    [Fact]
    public void Absent_enum_set_is_absent()
    {
        var (reader, _) = ReaderFor("?status=active");

        Assert.Equal(FieldState.Absent, reader.EnumSet("role", Roles).State);
    }

    [Theory]
    [InlineData("?limit=05", 5)]
    [InlineData("?limit=100", 100)]
    [InlineData("?limit=1", 1)]
    [InlineData("", 20)]
    public void Page_reads_limit_with_a_default(string queryString, int expected)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(expected, reader.Page().Limit);
        Assert.False(errors.Any);
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=101")]
    [InlineData("?limit=-1")]
    [InlineData("?limit=1.0")]
    [InlineData("?limit=%2B5")]
    [InlineData("?limit=abc")]
    [InlineData("?limit=99999999999999999999")]
    [InlineData("?limit=")]
    [InlineData("?limit=%205")]
    [InlineData("?limit=1&limit=2")]
    public void Invalid_limit_is_keyed_limit(string queryString)
    {
        var (reader, errors) = ReaderFor(queryString);

        reader.Page();

        Assert.True(errors.Has("limit"));
    }

    [Fact]
    public void Integer_allows_a_leading_minus()
    {
        var (reader, _) = ReaderFor("?n=-007");

        Assert.Equal(-7, reader.Integer("n", -10, 10).Value);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("?cursor=", null)]
    [InlineData("?cursor=abc", "abc")]
    public void Page_reads_cursor_with_empty_as_absent(string queryString, string? expected)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(expected, reader.Page().Cursor);
        Assert.False(errors.Any);
    }

    [Theory]
    [InlineData("?cursor=a&cursor=b")]
    [InlineData("?cursor=&cursor=")]
    public void Repeated_cursor_is_a_validation_error(string queryString)
    {
        var (reader, errors) = ReaderFor(queryString);

        reader.Page();

        Assert.True(errors.Has("cursor"));
    }

    [Theory]
    [InlineData("?b=true", true)]
    [InlineData("?b=false", false)]
    public void Boolean_accepts_true_and_false(string queryString, bool expected)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(expected, reader.Boolean("b").Value);
        Assert.False(errors.Any);
    }

    [Theory]
    [InlineData("?b=True")]
    [InlineData("?b=1")]
    [InlineData("?b=")]
    [InlineData("?b=yes")]
    [InlineData("?b=true&b=true")]
    public void Boolean_rejects_anything_else(string queryString)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(FieldState.Invalid, reader.Boolean("b").State);
        Assert.True(errors.Has("b"));
    }

    [Fact]
    public void Date_parses_a_calendar_date()
    {
        var (reader, _) = ReaderFor("?d=2026-02-28");

        Assert.Equal(new DateOnly(2026, 2, 28), reader.Date("d").Value);
    }

    [Theory]
    [InlineData("?d=2026-2-01")]
    [InlineData("?d=2026-02-30")]
    [InlineData("?d=0000-01-01")]
    [InlineData("?d=2026-02-01T00:00:00Z")]
    [InlineData("?d=")]
    [InlineData("?d=2026-02-01&d=2026-02-01")]
    public void Date_rejects_anything_else(string queryString)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(FieldState.Invalid, reader.Date("d").State);
        Assert.True(errors.Has("d"));
    }

    [Theory]
    [InlineData("?sort=-name", FieldState.Value)]
    [InlineData("?sort=NAME", FieldState.Invalid)]
    [InlineData("?sort=", FieldState.Invalid)]
    [InlineData("?sort=name&sort=name", FieldState.Invalid)]
    [InlineData("", FieldState.Absent)]
    public void Enum_takes_one_allowed_value(string queryString, FieldState expected)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(expected, reader.Enum("sort", ["name", "-name"]).State);
        Assert.Equal(expected == FieldState.Invalid, errors.Has("sort"));
    }

    [Fact]
    public void Pattern_set_is_distinct_and_ordinally_sorted()
    {
        var (reader, _) = ReaderFor("?tag=b&tag=a&tag=b");

        Assert.Equal(["a", "b"], reader.PatternSet("tag", value => value.Length == 1).Value);
    }

    [Theory]
    [InlineData("?tag=a&tag=BAD")]
    [InlineData("?tag=")]
    public void Pattern_set_rejects_any_value_that_does_not_match(string queryString)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(FieldState.Invalid, reader.PatternSet("tag", value => value is "a" or "b").State);
        Assert.True(errors.Has("tag"));
    }

    [Theory]
    [InlineData("?memberId=abc", "abc")]
    [InlineData("?memberId=", "")]
    public void String_keeps_empty_values(string queryString, string expected)
    {
        var (reader, errors) = ReaderFor(queryString);

        Assert.Equal(expected, reader.String("memberId").Value);
        Assert.False(errors.Any);
    }

    [Fact]
    public void Repeated_string_is_invalid()
    {
        var (reader, errors) = ReaderFor("?memberId=a&memberId=a");

        Assert.Equal(FieldState.Invalid, reader.String("memberId").State);
        Assert.True(errors.Has("memberId"));
    }
}
