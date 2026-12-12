using System.Globalization;
using Toolshed.Infrastructure;

namespace Toolshed.Tools;

/// <summary>
/// TOOL-7 sort orders. Each sorts by one column, ascending or descending, with ties broken by <c>id</c> ascending, and
/// supplies the keyset predicate that resumes after a cursor's last item.
/// </summary>
public sealed class ToolSort
{
    public const string Default = "name";

    private static readonly IReadOnlyDictionary<string, ToolSort> ByName = new[]
    {
        Name(descending: false), Name(descending: true),
        Fee(descending: false), Fee(descending: true),
        CreatedAt(descending: false), CreatedAt(descending: true),
    }.ToDictionary(sort => sort.Value, StringComparer.Ordinal);

    public static IReadOnlyCollection<string> Values => ByName.Keys.ToList();

    private readonly string _column;
    private readonly bool _descending;
    private readonly Func<ToolRow, string> _keyOf;
    private readonly Func<string, object> _parseKey;

    private ToolSort(string value, string column, bool descending, Func<ToolRow, string> keyOf, Func<string, object> parseKey)
    {
        Value = value;
        _column = column;
        _descending = descending;
        _keyOf = keyOf;
        _parseKey = parseKey;
    }

    /// <summary>The <c>sort</c> parameter value, such as <c>-dailyFeeCents</c>.</summary>
    public string Value { get; }

    public static ToolSort Parse(string value) => ByName[value];

    /// <summary>The ORDER BY list for <c>tools t</c>.</summary>
    public string OrderBy => $"{_column} {(_descending ? "desc" : "asc")}, t.id";

    /// <summary>Rows after the cursor's item: <c>@afterKey</c> and <c>@afterId</c> are its sort key and id.</summary>
    public string After => $"({_column} {(_descending ? "<" : ">")} @afterKey or ({_column} = @afterKey and t.id > @afterId))";

    /// <summary>The sort key of <paramref name="tool"/> as carried in a cursor.</summary>
    public string KeyOf(ToolRow tool) => _keyOf(tool);

    /// <summary>A cursor's sort key as a parameter value for <see cref="After"/>.</summary>
    public object ParseKey(string key) => _parseKey(key);

    // The name sort compares the simple lower-case mapping by code point (GEN-10): name_lower is collate "C".
    private static ToolSort Name(bool descending) =>
        new(descending ? "-name" : "name", "t.name_lower", descending, tool => TextRules.Lower(tool.Name), key => key);

    private static ToolSort Fee(bool descending) =>
        new(descending ? "-dailyFeeCents" : "dailyFeeCents", "t.daily_fee_cents", descending,
            tool => tool.DailyFeeCents.ToString(CultureInfo.InvariantCulture),
            key => long.Parse(key, CultureInfo.InvariantCulture));

    private static ToolSort CreatedAt(bool descending) =>
        new(descending ? "-createdAt" : "createdAt", "t.created_at", descending,
            tool => tool.CreatedAt.Ticks.ToString(CultureInfo.InvariantCulture),
            key => new DateTime(long.Parse(key, CultureInfo.InvariantCulture), DateTimeKind.Utc));
}
