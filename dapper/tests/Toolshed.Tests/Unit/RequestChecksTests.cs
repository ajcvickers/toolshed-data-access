using Microsoft.AspNetCore.Http;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Errors;
using Toolshed.Infrastructure.Http;

namespace Toolshed.Tests.Unit;

/// <summary>GEN-8 steps 3–6, in order, for any resource: 404, 403 forbidden, 403 member-suspended, 428, 412.</summary>
public class RequestChecksTests
{
    private sealed record Thing(string Owner, string ETag);

    private static readonly Thing Mine = new("me", "\"v1\"");
    private static readonly Thing Theirs = new("them", "\"v1\"");

    private static HttpContext Request(string method, Role role = Role.Member, bool suspended = false, string? ifMatch = null)
    {
        var http = new DefaultHttpContext { Request = { Method = method } };
        if (ifMatch is not null) http.Request.Headers.IfMatch = ifMatch;
        http.SetCaller(new Caller("me", role, suspended));
        return http;
    }

    private static Task<Thing> Check(HttpContext http, Thing? thing, Role minimumRole = Role.Member, bool forbidden = false, bool ifMatch = false) =>
        RequestChecks.ResourceAsync(http, () => Task.FromResult(thing), owner: t => t.Owner, minimumRole: minimumRole,
            forbidden: _ => forbidden, etag: ifMatch ? t => t.ETag : null);

    private static async Task<string> ProblemOf(Func<Task> act) => (await Assert.ThrowsAsync<ApiException>(act)).TypeName;

    [Fact]
    public async Task A_missing_resource_is_404_before_everything_else()
    {
        var http = Request("POST", suspended: true);

        Assert.Equal("not-found", await ProblemOf(() => Check(http, null, Role.Admin, forbidden: true, ifMatch: true)));
    }

    [Fact]
    public async Task Another_members_resource_is_404_for_a_member_but_visible_to_staff()
    {
        Assert.Equal("not-found", await ProblemOf(() => Check(Request("GET"), Theirs)));
        Assert.Same(Theirs, await Check(Request("GET", Role.Staff), Theirs));
    }

    [Fact]
    public async Task Role_and_forbidden_rules_come_before_suspension()
    {
        Assert.Equal("forbidden", await ProblemOf(() => Check(Request("POST", suspended: true), Mine, Role.Staff)));
        Assert.Equal("forbidden", await ProblemOf(() => Check(Request("POST", suspended: true), Mine, forbidden: true)));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Suspension_stops_every_state_change_before_preconditions(string method)
    {
        var http = Request(method, suspended: true);

        Assert.Equal("member-suspended", await ProblemOf(() => Check(http, Mine, ifMatch: true)));
    }

    [Fact]
    public async Task A_suspended_member_can_still_read()
    {
        Assert.Same(Mine, await Check(Request("GET", suspended: true), Mine));
    }

    [Fact]
    public async Task Preconditions_come_last_428_then_412()
    {
        Assert.Equal("precondition-required", await ProblemOf(() => Check(Request("PATCH"), Mine, ifMatch: true)));
        Assert.Equal("precondition-failed", await ProblemOf(() => Check(Request("PATCH", ifMatch: "\"v0\""), Mine, ifMatch: true)));
        Assert.Same(Mine, await Check(Request("PATCH", ifMatch: "\"v1\""), Mine, ifMatch: true));
    }

    [Fact]
    public void Without_a_resource_role_comes_before_suspension()
    {
        Assert.Equal("forbidden", Assert.Throws<ApiException>(() => RequestChecks.Authorize(Request("POST", suspended: true), Role.Staff)).TypeName);
        Assert.Equal("forbidden", Assert.Throws<ApiException>(() => RequestChecks.Authorize(Request("POST", suspended: true), forbidden: true)).TypeName);
        Assert.Equal("member-suspended", Assert.Throws<ApiException>(() => RequestChecks.Authorize(Request("POST", suspended: true))).TypeName);
        RequestChecks.Authorize(Request("GET", suspended: true));
    }
}
