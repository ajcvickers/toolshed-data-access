using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Toolshed.Api.Infrastructure;
using Toolshed.Tests.Support;

namespace Toolshed.Tests;

/// <summary>
/// GEN-8 steps 3 (404), 4 (403 forbidden) and 5 (403 member-suspended) on every endpoint behind the request pipeline.
/// Each request also has the later problems (no If-Match, a body that is not JSON), so the earlier step must win.
/// The matrix must list every such endpoint: a new endpoint fails the first test until it is added here.
/// </summary>
public class PrecedenceMatrixTests(ApiFixture fixture) : ApiTest(fixture)
{
    private enum Kind { None, Member, Tool, Reservation, Loan, LedgerEntry }

    /// <summary>The role an endpoint needs; Special ones (MEM-7, RES-1, TOOL-7) have their own tests.</summary>
    private enum Needs { Anyone, Staff, Admin, AdminOrSelf, Special }

    private sealed record Row(string Method, string Route, Kind Kind, Needs Needs)
    {
        public bool ChangesState => Method is not "GET";
        public override string ToString() => $"{Method} {Route}";
    }

    private static readonly Row[] Matrix =
    [
        new("POST", "/members", Kind.None, Needs.Admin),
        new("GET", "/members", Kind.None, Needs.Staff),
        new("GET", "/members/me", Kind.None, Needs.Anyone),
        new("GET", "/members/{id}", Kind.Member, Needs.Anyone),
        new("PATCH", "/members/{id}", Kind.Member, Needs.Special),
        new("POST", "/members/{id}/api-key", Kind.Member, Needs.AdminOrSelf),
        new("POST", "/members/{id}/payments", Kind.Member, Needs.Staff),
        new("GET", "/members/{id}/statement", Kind.Member, Needs.Anyone),
        new("POST", "/tools", Kind.None, Needs.Staff),
        new("POST", "/tools/import", Kind.None, Needs.Staff),
        new("GET", "/tools", Kind.None, Needs.Special),
        new("GET", "/tools/{id}", Kind.Tool, Needs.Anyone),
        new("GET", "/tools/{id}/availability", Kind.Tool, Needs.Anyone),
        new("PATCH", "/tools/{id}", Kind.Tool, Needs.Staff),
        new("DELETE", "/tools/{id}", Kind.Tool, Needs.Staff),
        new("POST", "/reservations", Kind.None, Needs.Special),
        new("GET", "/reservations", Kind.None, Needs.Anyone),
        new("GET", "/reservations/{id}", Kind.Reservation, Needs.Anyone),
        new("POST", "/reservations/{id}/cancel", Kind.Reservation, Needs.Anyone),
        new("POST", "/loans", Kind.None, Needs.Staff),
        new("GET", "/loans", Kind.None, Needs.Anyone),
        new("GET", "/loans/{id}", Kind.Loan, Needs.Anyone),
        new("POST", "/loans/{id}/return", Kind.Loan, Needs.Staff),
        new("POST", "/ledger-entries/{id}/waive", Kind.LedgerEntry, Needs.Staff),
        new("GET", "/reports/utilization", Kind.None, Needs.Staff),
        new("GET", "/reports/overdue", Kind.None, Needs.Staff),
    ];

    /// <summary>A suspended member, staff and second admin, each with resources, and another member's resources.</summary>
    private sealed record World(
        NewMember Member, NewMember Staff, NewMember Admin, Dictionary<Kind, string> Own, Dictionary<Kind, string> Others);

    [Fact]
    public void Matrix_lists_every_endpoint_behind_the_request_pipeline()
    {
        var actual = Fixture.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<AccessPolicy>() is not null)
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
                .Select(method => $"{method} /{e.RoutePattern.RawText!.TrimStart('/')}"))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(Matrix.Select(r => r.ToString()).Order(StringComparer.Ordinal).ToArray(), actual);
    }

    [Fact]
    public async Task GEN_8_step_3_not_found_comes_before_permission_and_suspension()
    {
        var world = await BuildAsync();
        foreach (var row in Matrix.Where(r => r.Kind != Kind.None))
        {
            // Another member's resource is "not found" for a member-role caller (AUTH-5); a missing one for anyone.
            if (row.Kind != Kind.Tool)
                await ExpectAsync(row, world.Others[row.Kind], world.Member.Key, "not-found");
            await ExpectAsync(row, "no-such-id", world.Member.Key, "not-found");
            await ExpectAsync(row, "no-such-id", world.Admin.Key, "not-found");
        }
    }

    [Fact]
    public async Task GEN_8_step_4_forbidden_comes_before_suspension()
    {
        var world = await BuildAsync();
        foreach (var row in Matrix.Where(r => r.Needs is Needs.Staff or Needs.Admin or Needs.AdminOrSelf))
        {
            if (row.Needs is Needs.AdminOrSelf)
            {
                await ExpectAsync(row, world.Own[row.Kind], world.Staff.Key, "forbidden"); // staff, not self
                continue;
            }
            await ExpectAsync(row, row.Kind == Kind.None ? null : world.Own[row.Kind], world.Member.Key, "forbidden");
            if (row.Needs is Needs.Admin)
                await ExpectAsync(row, null, world.Staff.Key, "forbidden");
        }
    }

    [Fact]
    public async Task GEN_8_step_5_suspended_comes_before_preconditions_validation_and_rules()
    {
        var world = await BuildAsync();
        foreach (var row in Matrix.Where(r => r.ChangesState))
            await ExpectAsync(row, row.Kind == Kind.None ? null : world.Others[row.Kind], world.Admin.Key, "member-suspended");
    }

    [Fact]
    public async Task AUTH_4_suspended_callers_can_still_read()
    {
        var world = await BuildAsync();
        foreach (var row in Matrix.Where(r => !r.ChangesState))
        {
            var path = row.Route.Replace("{id}", row.Kind == Kind.None ? null : world.Others[row.Kind], StringComparison.Ordinal)
                       + RequiredQuery.GetValueOrDefault(row.Route, "");
            var r = await Api.Get(path, key: world.Admin.Key);
            Assert.True(r.Status == 200, $"{row}: {r}");
        }
    }

    /// <summary>The query parameters some reads require (otherwise they answer 400).</summary>
    private static readonly Dictionary<string, string> RequiredQuery = new(StringComparer.Ordinal)
    {
        ["/members/{id}/statement"] = "?from=2026-01-01&to=2026-12-31",
        ["/tools/{id}/availability"] = "?from=2026-03-01&to=2026-03-31",
        ["/reports/utilization"] = "?from=2026-01-01&to=2026-12-31",
    };

    private async Task ExpectAsync(Row row, string? id, string key, string problemType)
    {
        var r = await SendAsync(row, id, key);
        Assert.True(r.ProblemType == problemType, $"{row} with id {id ?? "-"}: expected {problemType}, got {r}");
    }

    private Task<Resp> SendAsync(Row row, string? id, string key) =>
        Api.Raw(new HttpMethod(row.Method), row.Route.Replace("{id}", id, StringComparison.Ordinal),
            row.ChangesState ? "not json" : null, key);

    private async Task<World> BuildAsync()
    {
        var member = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var staff = await Api.NewMemberAsync("staff");
        var admin = await Api.NewMemberAsync("admin");

        async Task<Dictionary<Kind, string>> ResourcesOf(NewMember owner)
        {
            var reservation = await Api.ReserveOk((await Api.NewToolAsync()).Id, "2026-03-10", "2026-03-11", memberId: owner.Id);
            var loan = await Api.WalkInOk((await Api.NewToolAsync()).Id, owner.Id, "2026-03-03");
            var entry = (await Api.EntriesAsync(owner.Id)).Single().GetProperty("id").GetString()!; // the rental fee
            return new Dictionary<Kind, string>
            {
                [Kind.Member] = owner.Id,
                [Kind.Tool] = (await Api.NewToolAsync()).Id,
                [Kind.Reservation] = reservation,
                [Kind.Loan] = loan,
                [Kind.LedgerEntry] = entry,
            };
        }

        var own = await ResourcesOf(member);
        var others = await ResourcesOf(other);
        foreach (var suspended in new[] { member, staff, admin }) await Api.SuspendAsync(suspended.Id);
        return new World(member, staff, admin, own, others);
    }
}
