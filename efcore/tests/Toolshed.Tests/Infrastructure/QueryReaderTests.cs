using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Infrastructure;

public class QueryReaderTests
{
    private static (QueryReader Reader, Errors Errors) Read(string query)
    {
        var errors = new Errors();
        return (new QueryReader(new QueryCollection(QueryHelpers.ParseQuery(query)), errors), errors);
    }

    [Fact]
    public void Repeated_single_is_error()
    {
        var (q, errors) = Read("q=a&q=");
        Assert.Equal(Presence.Invalid, q.Single("q", emptyIsAbsent: true).Presence);
        Assert.Equal(["q"], errors.ToDictionary().Keys);
    }

    [Fact]
    public void Empty_q_is_absent_when_flagged()
    {
        var (q, errors) = Read("q=");
        Assert.Equal(Presence.Absent, q.Single("q", emptyIsAbsent: true).Presence);
        Assert.False(errors.Any);
    }

    [Fact]
    public void Empty_value_is_a_value_when_not_flagged()
    {
        var (q, _) = Read("memberId=");
        var v = q.Single("memberId");
        Assert.True(v.Ok);
        Assert.Equal("", v.Value);
    }

    [Theory]
    [InlineData("05", 5)]
    [InlineData("-3", -3)]
    public void Integer_parses(string s, long expected)
    {
        var (q, errors) = Read("n=" + s);
        Assert.Equal(expected, q.Integer("n", -100, 100).Value);
        Assert.False(errors.Any);
    }

    [Theory]
    [InlineData("5.0")]
    [InlineData("%2B5")]
    [InlineData("")]
    [InlineData("1e2")]
    [InlineData("101")]
    [InlineData("99999999999999999999999")]
    public void Integer_rejects(string s)
    {
        var (q, errors) = Read("n=" + s);
        Assert.False(q.Integer("n", -100, 100).Ok);
        Assert.True(errors.Has("n"));
    }

    [Fact]
    public void Boolean_parses()
    {
        var (q, _) = Read("a=true&b=false");
        Assert.True(q.Boolean("a").Value);
        Assert.False(q.Boolean("b").Value);
    }

    [Theory]
    [InlineData("True")]
    [InlineData("1")]
    [InlineData("")]
    public void Boolean_rejects(string s)
    {
        var (q, errors) = Read("b=" + s);
        Assert.False(q.Boolean("b").Ok);
        Assert.True(errors.Has("b"));
    }

    [Fact]
    public void EnumSet_reads_all_and_keys_any_invalid()
    {
        var (q, errors) = Read("status=active&status=suspended");
        Assert.Equal([MemberStatus.Active, MemberStatus.Suspended], q.EnumSet<MemberStatus>("status"));
        Assert.False(errors.Any);

        var (q2, errors2) = Read("status=active&status=Active");
        q2.EnumSet<MemberStatus>("status");
        Assert.Equal(["status"], errors2.ToDictionary().Keys);
    }

    [Fact]
    public void Absent_parameter_is_absent()
    {
        var (q, errors) = Read("");
        Assert.Equal(Presence.Absent, q.Date("from").Presence);
        Assert.Empty(q.Many("tag"));
        Assert.False(errors.Any);
    }
}
