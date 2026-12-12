using System.Text.Json;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Clock;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Http;
using Toolshed.Infrastructure.Json;
using Toolshed.Infrastructure.Paging;

namespace Toolshed.Tools;

/// <summary>§4 over HTTP.</summary>
public static class ToolsEndpoints
{
    public static IEndpointRouteBuilder MapTools(this IEndpointRouteBuilder app)
    {
        var tools = app.MapGroup("/tools");
        tools.MapGet("", Search);
        tools.MapPost("", Create);
        tools.MapPost("/import", Import);
        tools.MapGet("/{id}", GetById);
        tools.MapPatch("/{id}", Patch);
        tools.MapDelete("/{id}", Retire);
        tools.MapGet("/{id}/availability", GetAvailability);
        return app;
    }

    private const string SearchEndpoint = "GET /tools";

    /// <summary>TOOL-7: any role searches tools, paginated.</summary>
    private static async Task<IResult> Search(HttpContext http, RequestDb db, IClock clock, CursorCodec cursors)
    {
        // Only staff may include retired tools. This is GEN-8 step 4, so it comes before the repeat rule of step 7.
        RequestChecks.Authorize(http,
            forbidden: !http.GetCaller().IsStaff && http.Request.Query["includeRetired"].Contains("true"));

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var q = query.Text("q");
        var category = query.Enum("category", ToolInput.Categories);
        var tags = query.PatternSet("tag", ToolInput.IsTag);
        var conditions = query.EnumSet("condition", ToolInput.Conditions);
        var maxDailyFeeCents = query.Integer("maxDailyFeeCents", 0, BodyReader.MaxSafeInteger);
        var availableFrom = query.Date("availableFrom");
        var availableTo = query.Date("availableTo");
        var includeRetired = query.Boolean("includeRetired");
        var sortValue = query.Enum("sort", ToolSort.Values);
        var page = query.Page();
        // The pair must be given together; only the missing one is keyed, and the order is keyed by the later one (GEN-7).
        if (availableFrom.State == FieldState.Absent && availableTo.State != FieldState.Absent)
        {
            errors.Add("availableFrom", "is required with availableTo");
        }
        if (availableTo.State == FieldState.Absent && availableFrom.State != FieldState.Absent)
        {
            errors.Add("availableTo", "is required with availableFrom");
        }
        if (availableFrom.HasValue && availableTo.HasValue && availableFrom.Value >= availableTo.Value)
        {
            errors.Add("availableTo", "must be after availableFrom");
        }
        errors.ThrowIfAny();

        var sort = ToolSort.Parse(sortValue.Value ?? ToolSort.Default);
        var search = new ToolSearch(
            q.Value, category.Value, tags.Value, conditions.Value,
            maxDailyFeeCents.HasValue ? maxDailyFeeCents.Value : null,
            availableFrom.HasValue ? availableFrom.Value : null,
            availableTo.HasValue ? availableTo.Value : null,
            includeRetired.Value);
        var filters = ToolListFilters.Of(search, sort);
        object? afterKey = null;
        string? afterId = null;
        if (page.Cursor is not null)
        {
            var keys = await cursors.DecodeAsync(SearchEndpoint, filters, page.Cursor, http.RequestAborted);
            afterKey = sort.ParseKey(keys[0]);
            afterId = keys[1];
        }
        var connection = await db.ConnectionAsync(http.RequestAborted);
        var rows = await ToolQueries.SearchAsync(connection, search, sort, afterKey, afterId, take: page.Limit + 1, clock.Today);

        return Results.Json(await Page.FromAsync(rows, page.Limit, ToolResource.From, last =>
            cursors.EncodeAsync(SearchEndpoint, filters, [sort.KeyOf(last), last.Id], http.RequestAborted)));
    }

    /// <summary>TOOL-1: staff create a tool.</summary>
    private static async Task<IResult> Create(HttpContext http, RequestDb db, IClock clock)
    {
        RequestChecks.Authorize(http, Role.Staff);

        var errors = new ValidationErrors();
        var body = new BodyReader(await JsonBody.ReadObjectAsync(http.Request, http.RequestAborted), errors);
        var values = ToolInput.Read(body, patch: false);
        errors.ThrowIfAny();

        var tool = ToolInput.NewTool(values, clock.UtcNow);
        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        await ToolCatalog.AddAsync(connection, transaction, tool);

        http.Response.Headers.ETag = ToolResource.ETagOf(tool);
        return Results.Created($"/tools/{tool.Id}", ToolResource.From(tool));
    }

    /// <summary>TOOL-6: staff create 1–500 tools at once, all or nothing.</summary>
    private static async Task<IResult> Import(HttpContext http, RequestDb db, IClock clock)
    {
        RequestChecks.Authorize(http, Role.Staff);

        var errors = new ValidationErrors();
        var json = await JsonBody.ReadObjectAsync(http.Request, http.RequestAborted);
        if (!json.TryGetProperty("tools", out var list)
            || list.ValueKind != JsonValueKind.Array
            || list.GetArrayLength() is < 1 or > 500)
        {
            errors.Add("tools", "must be an array of 1 to 500 tools");
            errors.ThrowIfAny(); // the only key in this case
        }

        // One entry per item; null for an item that is not an object.
        var items = list.EnumerateArray().Select((item, i) =>
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"tools[{i}]", "must be an object");
                return null;
            }
            return ToolInput.Read(new BodyReader(item, errors, keyPrefix: $"tools[{i}]."), patch: false);
        }).ToList();

        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var tools = await ToolCatalog.ImportAsync(connection, transaction, items, errors, clock.UtcNow);
        return Results.Json(new { items = tools.Select(ToolResource.From) }, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>TOOL-3: any role; retired tools too.</summary>
    private static async Task<IResult> GetById(string id, HttpContext http, RequestDb db)
    {
        var connection = await db.ConnectionAsync(http.RequestAborted);
        var tool = await RequestChecks.ResourceAsync(http, load: () => ToolQueries.FindAsync(connection, id));

        var etag = ToolResource.ETagOf(tool);
        http.Response.Headers.ETag = etag;
        return ETags.MatchesIfNoneMatch(http.Request, etag)
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : Results.Json(ToolResource.From(tool));
    }

    /// <summary>TOOL-4: staff patch a tool, retired or not, guarded by <c>If-Match</c>.</summary>
    private static async Task<IResult> Patch(string id, HttpContext http, RequestDb db)
    {
        // Read before taking the row lock, so a slow body doesn't hold it; a body that isn't an object fails at step 7.
        var json = await JsonBody.TryReadObjectAsync(http.Request, http.RequestAborted);

        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var tool = await RequestChecks.ResourceAsync(http,
            load: () => ToolQueries.FindForUpdateAsync(connection, id, transaction),
            minimumRole: Role.Staff,
            etag: ToolResource.ETagOf);

        var errors = new ValidationErrors();
        var patch = ToolInput.Read(new BodyReader(json ?? throw JsonBody.NotAnObject(), errors), patch: true);
        errors.ThrowIfAny();

        var updated = ToolInput.Apply(tool, patch);
        await ToolCatalog.UpdateAsync(connection, transaction, updated);

        http.Response.Headers.ETag = ToolResource.ETagOf(updated);
        return Results.Json(ToolResource.From(updated));
    }

    /// <summary>TOOL-5: staff retire a tool that has no reservation or active loan. The body is ignored (GEN-1).</summary>
    private static async Task<IResult> Retire(string id, HttpContext http, RequestDb db, IClock clock)
    {
        var (connection, transaction) = await db.BeginAsync(http.RequestAborted);
        var tool = await RequestChecks.ResourceAsync(http,
            load: () => ToolQueries.FindForUpdateAsync(connection, id, transaction),
            minimumRole: Role.Staff,
            etag: ToolResource.ETagOf);

        await ToolCatalog.RetireAsync(connection, transaction, tool, clock.Today);
        return Results.NoContent();
    }

    /// <summary>
    /// TOOL-8: any role gets a tool's blocking intervals (RES-6) that overlap <c>[from, to)</c>, clipped to it. The tool's
    /// condition and retirement don't matter.
    /// </summary>
    private static async Task<IResult> GetAvailability(string id, HttpContext http, RequestDb db, IClock clock)
    {
        var connection = await db.ConnectionAsync(http.RequestAborted);
        var tool = await RequestChecks.ResourceAsync(http, load: () => ToolQueries.FindAsync(connection, id));

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var from = query.Date("from");
        var to = query.Date("to");
        if (from.State == FieldState.Absent) errors.Add("from", "is required");
        if (to.State == FieldState.Absent) errors.Add("to", "is required");
        if (from.HasValue && to.HasValue && to.Value.DayNumber - from.Value.DayNumber is < 1 or > 90)
        {
            errors.Add("to", "must be 1 to 90 days after from");
        }
        errors.ThrowIfAny();

        var busy = await ToolQueries.BusyAsync(connection, tool.Id, from.Value, to.Value, clock.Today);
        return Results.Json(new
        {
            busy = busy.Select(b => new { from = Formats.Date(b.StartDate), to = Formats.Date(b.EndDate), kind = b.Kind }),
        });
    }

    /// <summary>
    /// The effective filters a <c>GET /tools</c> cursor is bound to (PAGE-3): defaults (<c>includeRetired=false</c>,
    /// <c>sort=name</c>) are the same as absent.
    /// </summary>
    private sealed record ToolListFilters(
        string? Q, string? Category, IReadOnlyList<string>? Tag, IReadOnlyList<string>? Condition, long? MaxDailyFeeCents,
        DateOnly? AvailableFrom, DateOnly? AvailableTo, bool? IncludeRetired, string? Sort)
    {
        public static ToolListFilters Of(ToolSearch search, ToolSort sort) => new(
            search.Q, search.Category, search.Tags, search.Conditions, search.MaxDailyFeeCents, search.AvailableFrom,
            search.AvailableTo, search.IncludeRetired ? true : null, sort.Value == ToolSort.Default ? null : sort.Value);
    }
}
