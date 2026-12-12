using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-7: GET /tools (any role), paginated search.</summary>
public static class SearchTools
{
    private const string Endpoint = "tools";
    private const string DefaultSort = "name";

    /// <summary>The sorts, each tie-broken by id ascending; names compare by their lower-cased form, ordinally.</summary>
    private static readonly Dictionary<string, KeysetOrder<Tool>> Orders = new(StringComparer.Ordinal)
    {
        ["name"] = KeysetOrder<Tool>.By(t => t.NameLower, KeyCodecs.Text),
        ["-name"] = KeysetOrder<Tool>.By(t => t.NameLower, KeyCodecs.Text, descending: true),
        ["dailyFeeCents"] = KeysetOrder<Tool>.By(t => t.DailyFeeCents, KeyCodecs.Integer),
        ["-dailyFeeCents"] = KeysetOrder<Tool>.By(t => t.DailyFeeCents, KeyCodecs.Integer, descending: true),
        ["createdAt"] = KeysetOrder<Tool>.By(t => t.CreatedAt, KeyCodecs.Timestamp),
        ["-createdAt"] = KeysetOrder<Tool>.By(t => t.CreatedAt, KeyCodecs.Timestamp, descending: true),
    };

    /// <summary>
    /// TOOL-7 (GEN-8 step 4): only staff may include retired tools, also when includeRetired is repeated and any
    /// occurrence is true (this comes before the repeat check).
    /// </summary>
    public static ValueTask<bool> MaySearch(AccessContext access) => ValueTask.FromResult(
        access.Caller.IsStaff || !access.Http.Request.Query["includeRetired"].Any(v => v == "true"));

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db, CursorCodec cursors)
    {
        var errors = new Errors();
        var query = new QueryReader(http.Request.Query, errors);
        var text = query.Single("q", emptyIsAbsent: true);
        var category = query.Enum<ToolCategory>("category");
        var tags = query.Many("tag");
        if (tags.Any(t => !ToolRules.TagPattern().IsMatch(t))) errors.Add("tag", "each tag must match ^[a-z0-9-]{1,30}$.");
        var conditions = query.EnumSet<ToolCondition>("condition");
        var maxFee = query.Integer("maxDailyFeeCents", 0, 9_007_199_254_740_991);
        var (availableFrom, availableTo) = ReadAvailability(query, errors);
        var includeRetired = query.Boolean("includeRetired");
        var sortInput = query.Single("sort");
        if (sortInput.Ok && !Orders.ContainsKey(sortInput.Value)) errors.Add("sort", $"must be one of: {string.Join(", ", Orders.Keys)}.");
        var page = PageRequest.Read(query);
        if (errors.Any) return Problems.Validation(errors);

        var sort = sortInput.Ok ? sortInput.Value : DefaultSort;
        var withRetired = includeRetired is { Ok: true, Value: true };
        var filterKey = new FilterKey()
            .Add("q", text.Ok ? text.Value : null)
            .Add("category", category.Ok ? WireEnum.Name(category.Value) : null)
            .AddSet("tag", tags)
            .AddSet("condition", conditions.Select(WireEnum.Name))
            .Add("maxDailyFeeCents", maxFee.Ok ? maxFee.Value.ToString(CultureInfo.InvariantCulture) : null)
            .Add("availableFrom", availableFrom is { } f ? Wire.Date(f) : null)
            .Add("availableTo", availableTo is { } t ? Wire.Date(t) : null)
            .Add("includeRetired", withRetired ? "true" : null)
            .Add("sort", sort == DefaultSort ? null : sort)
            .ToString();

        var tools = db.Tools.AsNoTracking();
        if (!withRetired) tools = tools.Where(t => !t.Retired);
        if (text.Ok)
        {
            var lower = Text.Lower(text.Value);
            tools = tools.Where(t => t.NameLower.Contains(lower) || (t.DescriptionLower != null && t.DescriptionLower.Contains(lower)));
        }
        if (category.Ok) tools = tools.Where(t => t.Category == category.Value);
        foreach (var tag in tags.Distinct()) tools = tools.Where(t => t.Tags.Contains(tag)); // all given tags
        if (conditions.Count > 0) tools = tools.Where(t => conditions.Contains(t.Condition));
        if (maxFee.Ok) tools = tools.Where(t => t.DailyFeeCents <= maxFee.Value);
        if (availableFrom is { } from && availableTo is { } to)
            tools = BlockingIntervals.WhereFree(tools, db, from, to, ctx.Today);

        var pager = new Pager<Tool>(cursors, Endpoint, filterKey, page, Orders[sort]);
        if (pager.Query(tools) is not { } pageQuery) return Problems.Of(ProblemType.InvalidCursor);
        var rows = await pageQuery.ToListAsync();
        var next = pager.NextCursor(rows);
        return Reply.Ok(new Page<ToolDto>(rows.Select(ToolDto.From).ToList(), next));
    }

    /// <summary>availableFrom and availableTo must be given together, with availableFrom &lt; availableTo (keyed availableTo).</summary>
    private static (DateOnly? From, DateOnly? To) ReadAvailability(QueryReader query, Errors errors)
    {
        var from = query.Date("availableFrom");
        var to = query.Date("availableTo");
        if (from.Presence == Presence.Absent && to.Presence != Presence.Absent)
            errors.Add("availableFrom", "is required with availableTo.");
        if (to.Presence == Presence.Absent && from.Presence != Presence.Absent)
            errors.Add("availableTo", "is required with availableFrom.");
        if (from.Ok && to.Ok && from.Value >= to.Value)
            errors.Add("availableTo", "must be after availableFrom.");
        return from.Ok && to.Ok ? (from.Value, to.Value) : (null, null);
    }
}
