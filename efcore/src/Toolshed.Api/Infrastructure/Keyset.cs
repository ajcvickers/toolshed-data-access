using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace Toolshed.Api.Infrastructure;

public delegate bool KeyParser<TKey>(string text, out TKey key);

/// <summary>How a sort key is written into a cursor and read back.</summary>
public sealed record KeyCodec<TKey>(Func<TKey, string> Format, KeyParser<TKey> Parse);

public static class KeyCodecs
{
    public static readonly KeyCodec<string> Text = new(value => value, (string text, out string key) =>
    {
        key = text;
        return true;
    });

    public static readonly KeyCodec<long> Integer = new(
        value => value.ToString(CultureInfo.InvariantCulture),
        (string text, out long key) => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out key));

    public static readonly KeyCodec<DateOnly> Date = new(Wire.Date, Dates.TryParse);

    /// <summary>Timestamps are whole seconds (GEN-4), so Unix seconds identify them exactly.</summary>
    public static readonly KeyCodec<DateTimeOffset> Timestamp = new(
        value => value.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
        (string text, out DateTimeOffset key) =>
        {
            key = default;
            if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds)
                || seconds < DateTimeOffset.MinValue.ToUnixTimeSeconds() || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                return false;
            key = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return true;
        });
}

/// <summary>
/// A list order for keyset pagination (PAGE-2): by one key, ascending or descending, then always by id ascending.
/// Strings compare ordinally (the "C" collation on id and *_lower columns, GEN-10).
/// </summary>
public sealed class KeysetOrder<T>
{
    private static readonly MethodInfo StringCompare = typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!;

    private readonly Func<IQueryable<T>, IOrderedQueryable<T>> _sort;
    private readonly Func<T, string> _keyOf;
    private readonly Func<T, string> _idOf;
    private readonly Func<IQueryable<T>, string, string, IQueryable<T>?> _after;

    private KeysetOrder(Func<IQueryable<T>, IOrderedQueryable<T>> sort, Func<T, string> keyOf, Func<T, string> idOf,
        Func<IQueryable<T>, string, string, IQueryable<T>?> after)
    {
        _sort = sort;
        _keyOf = keyOf;
        _idOf = idOf;
        _after = after;
    }

    /// <summary>An order by the key (then id). T must have a string Id property.</summary>
    public static KeysetOrder<T> By<TKey>(Expression<Func<T, TKey>> key, KeyCodec<TKey> codec, bool descending = false)
    {
        var item = key.Parameters[0];
        var id = Expression.Lambda<Func<T, string>>(Expression.Property(item, "Id"), item);
        var keyOf = key.Compile();
        var idOf = id.Compile();

        return new KeysetOrder<T>(
            source => (descending ? source.OrderByDescending(key) : source.OrderBy(key)).ThenBy(id),
            value => codec.Format(keyOf(value)),
            idOf,
            (source, keyText, lastId) => codec.Parse(keyText, out var lastKey)
                ? source.Where(After(key.Body, id.Body, item, lastKey, lastId, descending))
                : null);
    }

    public IOrderedQueryable<T> Sort(IQueryable<T> source) => _sort(source);

    public string KeyOf(T value) => _keyOf(value);

    public string IdOf(T value) => _idOf(value);

    /// <summary>The items after (key, id) in this order, or null when the key can't be read.</summary>
    public IQueryable<T>? After(IQueryable<T> source, string key, string id) => _after(source, key, id);

    /// <summary>key beyond lastKey, or key = lastKey and id > lastId. The values become query parameters.</summary>
    private static Expression<Func<T, bool>> After<TKey>(Expression key, Expression id, ParameterExpression item,
        TKey lastKey, string lastId, bool descending)
    {
        var lastKeyValue = Expression.Property(Expression.Constant(new Holder<TKey>(lastKey)), nameof(Holder<TKey>.Value));
        var lastIdValue = Expression.Property(Expression.Constant(new Holder<string>(lastId)), nameof(Holder<string>.Value));
        var zero = Expression.Constant(0);

        // Strings have no > operator: compare string.Compare(key, lastKey) with 0 instead.
        Expression left = key, right = lastKeyValue;
        if (typeof(TKey) == typeof(string))
        {
            left = Expression.Call(StringCompare, key, lastKeyValue);
            right = zero;
        }
        var beyond = descending ? Expression.LessThan(left, right) : Expression.GreaterThan(left, right);
        var tie = Expression.AndAlso(
            Expression.Equal(key, lastKeyValue),
            Expression.GreaterThan(Expression.Call(StringCompare, id, lastIdValue), zero));
        return Expression.Lambda<Func<T, bool>>(Expression.OrElse(beyond, tie), item);
    }

    /// <summary>A captured value, so EF Core sends it as a parameter rather than inlining it into the SQL.</summary>
    private sealed class Holder<TValue>(TValue value)
    {
        public TValue Value { get; } = value;
    }
}

/// <summary>One page of a paginated list (PAGE-1..3): applies the cursor, the order and the limit, and makes the next cursor.</summary>
public sealed class Pager<T>(CursorCodec cursors, string endpoint, string filterKey, PageRequest page, KeysetOrder<T> order)
{
    /// <summary>The page's rows (plus one, to tell whether more follow), or null for an invalid cursor (GEN-8 step 8).</summary>
    public IQueryable<T>? Query(IQueryable<T> source)
    {
        if (page.Cursor is not null)
        {
            if (!cursors.TryDecode(page.Cursor, endpoint, filterKey, out var position)
                || position is not [{ } key, { } id]
                || order.After(source, key, id) is not { } after)
                return null;
            source = after;
        }
        return order.Sort(source).Take(page.Limit + 1);
    }

    /// <summary>Drops the extra row, if any, and returns the cursor after the page's last item (null on the last page).</summary>
    public string? NextCursor<TRow>(List<TRow> rows, Func<TRow, T> itemOf)
    {
        if (rows.Count <= page.Limit) return null;
        rows.RemoveAt(page.Limit);
        var last = itemOf(rows[^1]);
        return cursors.Encode(endpoint, filterKey, [order.KeyOf(last), order.IdOf(last)]);
    }

    public string? NextCursor(List<T> rows) => NextCursor(rows, row => row);
}
