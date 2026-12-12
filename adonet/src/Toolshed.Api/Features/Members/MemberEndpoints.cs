using System.Text.Json;
using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

public static class MemberEndpoints
{
    public static void MapMembers(this RouteGroupBuilder api)
    {
        api.MapPost("/members", CreateAsync);
        api.MapGet("/members", ListAsync);
        api.MapGet("/members/me", (HttpContext http, NpgsqlDataSource db) => GetAsync(http, db, http.Caller().Id));
        api.MapGet("/members/{id}", GetAsync);
        api.MapPatch("/members/{id}", PatchAsync);
        api.MapPost("/members/{id}/api-key", RotateApiKeyAsync);
    }

    private sealed record ApiKeyResponse(string ApiKey);

    /// <summary>MEM-1: admins create members; the response is the only one carrying the new key.</summary>
    private static async Task<IResult> CreateAsync(HttpContext http, NpgsqlDataSource db, AppClock clock)
    {
        var caller = http.Caller();
        Guard.Role(caller, Role.Admin);
        Guard.NotSuspended(caller);

        var errors = new ValidationErrors();
        var body = (await RequestBody.ReadAsync(http.Request)).Reader(errors);
        var email = MemberValidation.Email(body);
        var displayName = MemberValidation.DisplayName(body);
        var role = body.OptionalEnum("role", Roles.All) ?? "member";
        errors.ThrowIfAny();

        var id = Ids.NewId();
        var apiKey = Ids.NewApiKey();
        var now = clock.Now;
        var member = new MemberRow(id, email!, displayName!, role, MemberStatuses.Active, BalanceCents: 0, now, Version: 1,
            IsBuiltinAdmin: false);
        await using var conn = await db.OpenConnectionAsync();
        try
        {
            await MemberQueries.InsertAsync(conn, null, member, Ids.HashKey(apiKey));
        }
        catch (PostgresException ex) when (Db.IsUniqueViolation(ex, MemberQueries.EmailUniqueIndex))
        {
            throw Problems.Conflict(ProblemTypes.DuplicateEmail);
        }

        var created = new CreatedMemberResponse(id, email!, displayName!, role, MemberStatuses.Active, 0, now, apiKey);
        return ApiResult.Created(created, $"/members/{id}", ETags.Format(id, 1));
    }

    /// <summary>MEM-4, MEM-5: a member can read themselves; staff and admin can read anyone.</summary>
    private static async Task<IResult> GetAsync(HttpContext http, NpgsqlDataSource db, string id)
    {
        await using var conn = await db.OpenConnectionAsync();
        var member = await MemberVisibility.LoadAsync(conn, http.Caller(), id);
        return ETags.IfNoneMatchHits(http.Request, member.ETag)
            ? ApiResult.NotModified(member.ETag)
            : ApiResult.Ok(member.ToResponse(), member.ETag);
    }

    private static readonly SortSpec ListSort = new("m.created_at", "timestamptz", Descending: false, IdSql: "m.id");

    /// <summary>MEM-6: staff list members, filtered by role, status and a case-insensitive substring.</summary>
    private static async Task<IResult> ListAsync(HttpContext http, NpgsqlDataSource db, Pager pager)
    {
        Guard.Role(http.Caller(), Role.Staff);

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var roles = query.RepeatableEnum("role", Roles.All);
        var statuses = query.RepeatableEnum("status", MemberStatuses.All);
        var q = query.Text("q");
        var limit = query.Limit();
        var cursor = query.Cursor();
        errors.ThrowIfAny();

        var conditions = new List<string>();
        if (roles.Count > 0) conditions.Add("m.role = ANY(@roles)");
        if (statuses.Count > 0) conditions.Add("m.status = ANY(@statuses)");
        if (q is not null) conditions.Add($"{SqlText.Contains("m.email", "q")} OR {SqlText.Contains("m.display_name", "q")}");
        var filters = new FilterKey().AddSet("role", roles).AddSet("status", statuses).Add("q", q);

        await using var conn = await db.OpenConnectionAsync();
        var page = await pager.FetchAsync(conn, new PageRequest("members", filters, ListSort, limit, cursor),
            MemberQueries.Columns, MemberQueries.From, conditions,
            [("roles", roles.ToArray()), ("statuses", statuses.ToArray()), ("q", q)],
            MemberQueries.Read);
        return ApiResult.Ok(new Page<MemberResponse>(page.Items.Select(m => m.ToResponse()).ToList(), page.NextCursor));
    }

    /// <summary>MEM-7: merge patch of displayName (anyone, on themselves), role and status (admins only).</summary>
    private static async Task<IResult> PatchAsync(HttpContext http, NpgsqlDataSource db, string id)
    {
        var caller = http.Caller();
        var body = await RequestBody.ReadAsync(http.Request);
        await using var conn = await db.OpenConnectionAsync();

        var current = await MemberVisibility.LoadAsync(conn, caller, id);
        if (!caller.AtLeast(Role.Admin))
        {
            if (current.Id != caller.Id) throw Problems.Forbidden();
            if (ChangesProperty(body, "role", current.Role) || ChangesProperty(body, "status", current.Status))
                throw Problems.Forbidden();
        }

        Guard.NotSuspended(caller);
        ETags.RequireIfMatch(http.Request, current.ETag);

        var errors = new ValidationErrors();
        var reader = body.Reader(errors);
        var displayName = reader.Has("displayName") ? MemberValidation.DisplayName(reader) : null;
        var role = reader.Has("role") ? reader.RequiredEnum("role", Roles.All) : null;
        var status = reader.Has("status") ? reader.RequiredEnum("status", MemberStatuses.All) : null;
        errors.ThrowIfAny();

        await using var tx = await conn.BeginTransactionAsync();
        var locked = await MemberQueries.GetAsync(conn, tx, id, forUpdate: true) ?? throw Problems.NotFound();
        ETags.RequireIfMatch(http.Request, locked.ETag);

        var updated = locked with
        {
            DisplayName = displayName ?? locked.DisplayName,
            Role = role ?? locked.Role,
            Status = status ?? locked.Status,
        };
        if (locked.IsBuiltinAdmin && (updated.Role != locked.Role || updated.Status != locked.Status))
            throw Problems.Conflict(ProblemTypes.ProtectedMember);

        if (updated != locked)
        {
            updated = updated with { Version = locked.Version + 1 };
            await MemberQueries.UpdateAsync(conn, tx, updated);
        }

        await tx.CommitAsync();
        return ApiResult.Ok(updated.ToResponse(), updated.ETag);
    }

    /// <summary>MEM-8: admins, or the member themselves, get a new key; the old one stops working at once.</summary>
    private static async Task<IResult> RotateApiKeyAsync(HttpContext http, NpgsqlDataSource db, string id)
    {
        var caller = http.Caller();
        await using var conn = await db.OpenConnectionAsync();
        var member = await MemberVisibility.LoadAsync(conn, caller, id);
        if (!caller.AtLeast(Role.Admin) && member.Id != caller.Id) throw Problems.Forbidden();
        Guard.NotSuspended(caller);

        var apiKey = Ids.NewApiKey();
        await MemberQueries.SetApiKeyHashAsync(conn, id, Ids.HashKey(apiKey));
        return ApiResult.Ok(new ApiKeyResponse(apiKey));
    }

    /// <summary>
    /// MEM-7 step 4: whether the body sets a role or status that differs from the current value. Any value that is
    /// not the current string, including null, a non-string or an invalid value, counts as a change.
    /// </summary>
    private static bool ChangesProperty(RequestBody body, string name, string current) =>
        body.TryGet(name, out var value)
        && !(value.ValueKind == JsonValueKind.String && value.GetString() == current);
}
