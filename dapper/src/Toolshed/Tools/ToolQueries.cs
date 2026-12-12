using Dapper;
using Npgsql;
using Toolshed.Infrastructure;
using Toolshed.Reservations;

namespace Toolshed.Tools;

/// <summary>The TOOL-7 search filters as SQL parameters. A <c>null</c> filter matches everything.</summary>
public sealed record ToolSearch(
    string? Q,
    string? Category,
    IReadOnlyList<string>? Tags,
    IReadOnlyList<string>? Conditions,
    long? MaxDailyFeeCents,
    DateOnly? AvailableFrom,
    DateOnly? AvailableTo,
    bool IncludeRetired);

/// <summary>A blocking interval (RES-6) of one tool, as TOOL-8 reports it.</summary>
public sealed record BusyRow(string Kind, DateOnly StartDate, DateOnly EndDate);

/// <summary>The SQL for <c>tools</c>.</summary>
public static class ToolQueries
{
    /// <summary>Selects <see cref="ToolRow"/> columns from <c>tools t</c>.</summary>
    public const string SelectTool = """
        select t.id, t.asset_tag, t.name, t.description, t.category, t.tags, t.condition, t.daily_fee_cents,
               t.deposit_cents, t.retired, t.created_at
        from tools t
        """;

    /// <summary>The unique index that keeps asset tags unique among tools that are not retired (TOOL-2).</summary>
    public const string ActiveAssetTagIndex = "tools_active_asset_tag_key";

    public static Task<ToolRow?> FindAsync(NpgsqlConnection connection, string id, NpgsqlTransaction? transaction = null) =>
        !Ids.CouldExist(id)
            ? Task.FromResult<ToolRow?>(null)
            : connection.QuerySingleOrDefaultAsync<ToolRow>($"{SelectTool} where t.id = @id", new { id }, transaction);

    /// <summary>Locks the tool row for the rest of <paramref name="transaction"/>, so concurrent changes serialize (ETAG-4).</summary>
    public static Task<ToolRow?> FindForUpdateAsync(NpgsqlConnection connection, string id, NpgsqlTransaction transaction) =>
        !Ids.CouldExist(id)
            ? Task.FromResult<ToolRow?>(null)
            : connection.QuerySingleOrDefaultAsync<ToolRow>($"{SelectTool} where t.id = @id for no key update", new { id }, transaction);

    /// <summary>
    /// TOOL-7: up to <paramref name="take"/> tools matching <paramref name="search"/>, in <paramref name="sort"/> order,
    /// after the cursor's item (<paramref name="afterKey"/>, <paramref name="afterId"/>) when there is one. <c>q</c> is
    /// matched with strpos on the lower-cased columns, so every character in it is literal. The availability filter uses
    /// the blocking intervals (RES-6) as of <paramref name="today"/>.
    /// </summary>
    public static async Task<List<ToolRow>> SearchAsync(
        NpgsqlConnection connection, ToolSearch search, ToolSort sort, object? afterKey, string? afterId, int take,
        DateOnly today) =>
        (await connection.QueryAsync<ToolRow>($"""
            {SelectTool}
            where (@includeRetired or not t.retired)
              and (@q::text is null or strpos(t.name_lower, @q) > 0 or strpos(t.description_lower, @q) > 0)
              and (@category::text is null or t.category = @category)
              and (@tags::text[] is null or t.tags @> @tags::text[])
              and (@conditions::text[] is null or t.condition = any(@conditions::text[]))
              and (@maxDailyFeeCents::bigint is null or t.daily_fee_cents <= @maxDailyFeeCents)
              and (@availableFrom::date is null
                   or (not t.retired and t.condition <> 'broken'
                       and not exists (select 1 from ({BlockingIntervals.Sql}) b
                                       where b.tool_id = t.id and b.start_date < @availableTo and b.end_date > @availableFrom)))
              and (@afterId::text is null or {sort.After})
            order by {sort.OrderBy}
            limit @take
            """,
            new
            {
                includeRetired = search.IncludeRetired,
                q = search.Q is null ? null : TextRules.Lower(search.Q),
                category = search.Category,
                tags = search.Tags?.ToArray(),
                conditions = search.Conditions?.ToArray(),
                maxDailyFeeCents = search.MaxDailyFeeCents,
                availableFrom = search.AvailableFrom,
                availableTo = search.AvailableTo,
                today,
                afterKey,
                afterId,
                take,
            })).ToList();

    /// <summary>
    /// TOOL-8: the tool's blocking intervals (RES-6) as of <paramref name="today"/> that overlap <c>[from, to)</c>, clipped
    /// to it, by start, then end, with loans before reservations.
    /// </summary>
    public static Task<IEnumerable<BusyRow>> BusyAsync(
        NpgsqlConnection connection, string id, DateOnly from, DateOnly to, DateOnly today) =>
        connection.QueryAsync<BusyRow>($"""
            select b.kind, greatest(b.start_date, @from) as start_date, least(b.end_date, @to) as end_date
            from ({BlockingIntervals.Sql}) b
            where b.tool_id = @id and b.start_date < @to and b.end_date > @from
            order by 2, 3, case b.kind when 'loan' then 0 else 1 end
            """,
            new { id, from, to, today });

    /// <summary>
    /// TOOL-5: whether the tool has a <c>reserved</c> reservation or an active loan. Every one of them is a blocking
    /// interval (RES-6) as of <paramref name="today"/>, and every blocking interval is one of them.
    /// </summary>
    public static Task<bool> IsInUseAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string id, DateOnly today) =>
        connection.ExecuteScalarAsync<bool>(
            $"select exists (select 1 from ({BlockingIntervals.Sql}) b where b.tool_id = @id)", new { id, today }, transaction);

    /// <summary>The asset tags among <paramref name="tags"/> held by tools that are not retired (TOOL-6).</summary>
    public static async Task<HashSet<string>> TakenAssetTagsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyCollection<string> tags) =>
        (await connection.QueryAsync<string>(
            "select asset_tag from tools where not retired and asset_tag = any(@tags)",
            new { tags = tags.ToArray() },
            transaction)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Inserts a new tool. A tag held by another tool that is not retired raises a unique violation on <see cref="ActiveAssetTagIndex"/>.</summary>
    public static Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ToolRow tool) =>
        connection.ExecuteAsync("""
            insert into tools (id, asset_tag, name, name_lower, description, description_lower, category, tags, condition,
                               daily_fee_cents, deposit_cents, retired, created_at)
            values (@Id, @AssetTag, @Name, @NameLower, @Description, @DescriptionLower, @Category, @Tags, @Condition,
                    @DailyFeeCents, @DepositCents, @Retired, @CreatedAt)
            """,
            ToolParameters(tool),
            transaction);

    /// <summary>Writes every column of <paramref name="tool"/>. A tag held by another active tool raises a unique violation.</summary>
    public static Task UpdateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ToolRow tool) =>
        connection.ExecuteAsync("""
            update tools
            set asset_tag = @AssetTag, name = @Name, name_lower = @NameLower, description = @Description,
                description_lower = @DescriptionLower, category = @Category, tags = @Tags, condition = @Condition,
                daily_fee_cents = @DailyFeeCents, deposit_cents = @DepositCents, retired = @Retired
            where id = @Id
            """,
            ToolParameters(tool),
            transaction);

    /// <summary>Marks the tool retired (TOOL-5).</summary>
    public static Task RetireAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string id) =>
        connection.ExecuteAsync("update tools set retired = true where id = @id", new { id }, transaction);

    /// <summary>The row's columns as parameters, including the lower-cased search columns.</summary>
    private static object ToolParameters(ToolRow tool) => new
    {
        tool.Id,
        tool.AssetTag,
        tool.Name,
        NameLower = TextRules.Lower(tool.Name),
        tool.Description,
        DescriptionLower = tool.Description is null ? null : TextRules.Lower(tool.Description),
        tool.Category,
        tool.Tags,
        tool.Condition,
        tool.DailyFeeCents,
        tool.DepositCents,
        tool.Retired,
        tool.CreatedAt,
    };

    /// <summary>Sets the tool's condition, as a loan return does (LOAN-4); the tool's ETag changes with it (ETAG-1).</summary>
    public static Task SetConditionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string toolId, string condition) =>
        connection.ExecuteAsync(
            "update tools set condition = @condition where id = @toolId", new { condition, toolId }, transaction);
}
