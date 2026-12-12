using System.Globalization;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Clock;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Http;
using Toolshed.Infrastructure.Json;
using Toolshed.Infrastructure.Paging;

namespace Toolshed.Members;

/// <summary>§3 over HTTP.</summary>
public static class MembersEndpoints
{
    public static IEndpointRouteBuilder MapMembers(this IEndpointRouteBuilder app)
    {
        var members = app.MapGroup("/members");
        members.MapGet("", List);
        members.MapPost("", Create);
        members.MapGet("/me", GetMe);
        members.MapGet("/{id}", GetById);
        members.MapPatch("/{id}", Patch);
        members.MapPost("/{id}/api-key", RotateApiKey);
        return app;
    }

    private const string ListEndpoint = "GET /members";

    /// <summary>MEM-6: staff list members, filtered by role, status and <c>q</c>, by <c>createdAt</c> then <c>id</c>.</summary>
    private static async Task<IResult> List(HttpContext http, RequestDb db, CursorCodec cursors)
    {
        RequestChecks.Authorize(http, Role.Staff);

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var roles = query.EnumSet("role", RoleNames.All);
        var statuses = query.EnumSet("status", MemberInput.Statuses);
        var q = query.Text("q");
        var page = query.Page();
        errors.ThrowIfAny();

        var search = new MemberSearch(roles.Value, statuses.Value, q.Value);
        var filters = MemberListFilters.Of(search);
        DateTime? afterCreatedAt = null;
        string? afterId = null;
        if (page.Cursor is not null)
        {
            var keys = await cursors.DecodeAsync(ListEndpoint, filters, page.Cursor, http.RequestAborted);
            afterCreatedAt = new DateTime(long.Parse(keys[0], CultureInfo.InvariantCulture), DateTimeKind.Utc);
            afterId = keys[1];
        }

        var connection = await db.ConnectionAsync(http.RequestAborted);
        var rows = await MemberQueries.ListAsync(connection, search, afterCreatedAt, afterId, take: page.Limit + 1);

        return Results.Json(await Page.FromAsync(rows, page.Limit, MemberResource.From, last =>
            cursors.EncodeAsync(ListEndpoint, filters, [last.CreatedAt.Ticks.ToString(CultureInfo.InvariantCulture), last.Id],
                http.RequestAborted)));
    }

    /// <summary>MEM-1: an admin creates a member, who is issued an API key.</summary>
    private static async Task<IResult> Create(HttpContext http, RequestDb db, IClock clock, AuditLog audit)
    {
        RequestChecks.Authorize(http, Role.Admin);

        var errors = new ValidationErrors();
        var body = new BodyReader(await JsonBody.ReadObjectAsync(http.Request, http.RequestAborted), errors);
        var email = MemberInput.Email(body);
        var displayName = MemberInput.DisplayName(body, required: true, nullable: true);
        var role = body.Enum("role", required: false, RoleNames.All);
        errors.ThrowIfAny();

        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var (member, apiKey) = await Enrollment.EnrollAsync(
            connection, transaction, email.Value!, displayName.Value!, role.Value, clock.UtcNow);

        audit.Record(http, db, "member created", member.Id, $"role {member.Role}");
        http.Response.Headers.ETag = MemberResource.ETagOf(member);
        return Results.Created($"/members/{member.Id}", new CreatedMemberResource(MemberResource.From(member), apiKey));
    }

    /// <summary>MEM-4: exactly <c>GET /members/{ownId}</c>.</summary>
    private static Task<IResult> GetMe(HttpContext http, RequestDb db) => GetById(http.GetCaller().MemberId, http, db);

    /// <summary>MEM-5: members can get themselves; staff and admins can get anyone.</summary>
    private static async Task<IResult> GetById(string id, HttpContext http, RequestDb db)
    {
        var connection = await db.ConnectionAsync(http.RequestAborted);
        var member = await RequestChecks.ResourceAsync(http,
            load: () => MemberQueries.FindAsync(connection, id),
            owner: member => member.Id);
        return Represent(http, member);
    }

    /// <summary>MEM-7: a merge patch of <c>displayName</c>, <c>role</c> and <c>status</c>, guarded by <c>If-Match</c>.</summary>
    private static async Task<IResult> Patch(string id, HttpContext http, RequestDb db, AuditLog audit)
    {
        // Read before locking the member, so a slow body doesn't hold the lock, and because step 4 depends on the body's
        // role and status. A body that is not an object fails at step 7.
        var json = await JsonBody.TryReadObjectAsync(http.Request, http.RequestAborted);

        var caller = http.GetCaller();
        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var member = await RequestChecks.ResourceAsync(http,
            load: () => MemberQueries.FindForUpdateAsync(connection, id, transaction),
            owner: member => member.Id,
            forbidden: member => MemberUpdate.IsForbidden(caller, member, json),
            etag: MemberResource.ETagOf);

        var errors = new ValidationErrors();
        var body = new BodyReader(json ?? throw JsonBody.NotAnObject(), errors);
        var displayName = MemberInput.DisplayName(body, required: false, nullable: false);
        var role = body.Enum("role", required: false, RoleNames.All, nullable: false);
        var status = body.Enum("status", required: false, MemberInput.Statuses, nullable: false);
        errors.ThrowIfAny();

        var updated = await MemberUpdate.ApplyAsync(connection, transaction, member, displayName.Value, role.Value, status.Value);
        if (MemberUpdate.Describe(member, updated) is { Length: > 0 } changes)
        {
            audit.Record(http, db, "member changed", member.Id, changes);
        }
        http.Response.Headers.ETag = MemberResource.ETagOf(updated);
        return Results.Json(MemberResource.From(updated));
    }

    /// <summary>
    /// MEM-8: the admin or the member themselves replaces the member's API key; the old key stops working at once.
    /// The request body is ignored (GEN-1). The ETag does not change, since the key is not part of it.
    /// </summary>
    private static async Task<IResult> RotateApiKey(string id, HttpContext http, RequestDb db, AuditLog audit)
    {
        var caller = http.GetCaller();
        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var member = await RequestChecks.ResourceAsync(http,
            load: () => MemberQueries.FindAsync(connection, id, transaction),
            owner: member => member.Id,
            forbidden: member => caller.Role < Role.Admin && member.Id != caller.MemberId);

        var apiKey = ApiKeys.Generate();
        await MemberQueries.UpdateApiKeyHashAsync(connection, transaction, member.Id, ApiKeys.Hash(apiKey));
        audit.Record(http, db, "api-key rotated", member.Id);
        return Results.Json(new { apiKey });
    }

    /// <summary>A member response with its ETag, or 304 when <c>If-None-Match</c> matches (ETAG-3).</summary>
    private static IResult Represent(HttpContext http, MemberRow member)
    {
        var etag = MemberResource.ETagOf(member);
        http.Response.Headers.ETag = etag;
        return ETags.MatchesIfNoneMatch(http.Request, etag)
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : Results.Json(MemberResource.From(member));
    }

    /// <summary>The effective filters a <c>GET /members</c> cursor is bound to (PAGE-3).</summary>
    private sealed record MemberListFilters(IReadOnlyList<string>? Role, IReadOnlyList<string>? Status, string? Q)
    {
        public static MemberListFilters Of(MemberSearch search) => new(search.Roles, search.Statuses, search.Q);
    }
}
