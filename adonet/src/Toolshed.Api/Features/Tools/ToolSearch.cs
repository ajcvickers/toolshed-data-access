using Npgsql;
using Toolshed.Api.Features.Reservations;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-7: paginated tool search.</summary>
public static class ToolSearch
{
    private const string DefaultSort = "name";

    /// <summary>The sort parameter's values; a leading '-' means descending.</summary>
    private static readonly Dictionary<string, SortSpec> Sorts = new()
    {
        ["name"] = new(SqlText.LowerSortKey("t.name"), "text", false, "t.id"),
        ["-name"] = new(SqlText.LowerSortKey("t.name"), "text", true, "t.id"),
        ["dailyFeeCents"] = new("t.daily_fee_cents", "bigint", false, "t.id"),
        ["-dailyFeeCents"] = new("t.daily_fee_cents", "bigint", true, "t.id"),
        ["createdAt"] = new("t.created_at", "timestamptz", false, "t.id"),
        ["-createdAt"] = new("t.created_at", "timestamptz", true, "t.id"),
    };

    public static async Task<IResult> HandleAsync(HttpContext http, NpgsqlDataSource db, Pager pager, AppClock clock)
    {
        var caller = http.Caller();
        // GEN-8 step 4 comes before the repeat check, so look at every raw occurrence.
        if (!caller.AtLeast(Role.Staff) && http.Request.Query["includeRetired"].Contains("true"))
            throw Problems.Forbidden();

        var errors = new ValidationErrors();
        var query = new QueryReader(http.Request.Query, errors);
        var q = query.Text("q");
        var category = query.Enum("category", Categories.All);
        var tags = query.Repeatable("tag");
        if (!tags.All(ToolValidation.IsTag)) query.Error("tag", "Each tag must match ^[a-z0-9-]{1,30}$.");
        var conditions = query.RepeatableEnum("condition", Conditions.All);
        var maxDailyFee = query.Integer("maxDailyFeeCents", 0, JsonNumber.MaxSafeInteger);
        var (availableFrom, availableTo) = AvailableRange(http.Request.Query, query);
        var includeRetired = query.Boolean("includeRetired") ?? false;
        var sort = query.Enum("sort", Sorts.Keys) ?? DefaultSort;
        var limit = query.Limit();
        var cursor = query.Cursor();
        errors.ThrowIfAny();

        var where = new List<string>();
        if (!includeRetired) where.Add("NOT t.retired");
        if (q is not null) where.Add($"{SqlText.Contains("t.name", "q")} OR {SqlText.Contains("t.description", "q")}");
        if (category is not null) where.Add("t.category = @category");
        if (tags.Count > 0) where.Add("t.tags @> @tags");
        if (conditions.Count > 0) where.Add("t.condition = ANY(@conditions)");
        if (maxDailyFee is not null) where.Add("t.daily_fee_cents <= @maxDailyFee");
        if (availableFrom is not null)
            where.Add($"""
                t.condition <> 'broken' AND NOT t.retired AND NOT EXISTS (
                    SELECT 1 FROM ({BlockingIntervals.Sql}) b
                    WHERE b.tool_id = t.id AND b.from_date < @availableTo AND b.to_date > @availableFrom)
                """);

        var filters = new FilterKey()
            .Add("q", q)
            .Add("category", category)
            .AddSet("tag", tags)
            .AddSet("condition", conditions)
            .Add("maxDailyFeeCents", maxDailyFee?.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Add("availableFrom", availableFrom is null ? null : Dates.Format(availableFrom.Value))
            .Add("availableTo", availableTo is null ? null : Dates.Format(availableTo.Value))
            .Add("includeRetired", includeRetired ? "true" : null)
            .Add("sort", sort == DefaultSort ? null : sort);

        await using var conn = await db.OpenConnectionAsync();
        var page = await pager.FetchAsync(conn, new PageRequest("tools", filters, Sorts[sort], limit, cursor),
            ToolQueries.Columns, ToolQueries.From, where,
            [("q", q), ("category", category), ("tags", tags.ToArray()), ("conditions", conditions.ToArray()),
             ("maxDailyFee", maxDailyFee), ("availableFrom", availableFrom), ("availableTo", availableTo),
             ("today", clock.Today)],
            ToolQueries.Read);
        return ApiResult.Ok(new Page<ToolResponse>(page.Items.Select(t => t.ToResponse()).ToList(), page.NextCursor));
    }

    /// <summary>
    /// <c>availableFrom</c> and <c>availableTo</c> must be given together, with from &lt; to. A missing one is keyed
    /// for the pairing rule; the comparison is keyed by the later one (GEN-7).
    /// </summary>
    private static (DateOnly? From, DateOnly? To) AvailableRange(IQueryCollection raw, QueryReader query)
    {
        var from = query.Date("availableFrom");
        var to = query.Date("availableTo");
        var hasFrom = raw.ContainsKey("availableFrom");
        var hasTo = raw.ContainsKey("availableTo");
        if (hasFrom && !hasTo) query.Error("availableTo", "Is required with availableFrom.");
        if (hasTo && !hasFrom) query.Error("availableFrom", "Is required with availableTo.");
        if (from is not null && to is not null && from >= to) query.Error("availableTo", "Must be after availableFrom.");
        return from is not null && to is not null ? (from, to) : (null, null);
    }
}
