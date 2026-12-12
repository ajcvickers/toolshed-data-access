using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// The effective filters of a list request in canonical form (PAGE-3): defaults and "same as absent" values are
/// left out by the caller, repeated values become sorted sets, values are in parsed form, and <c>limit</c> is not
/// part of it.
/// </summary>
public sealed class FilterKey
{
    private readonly SortedDictionary<string, object> _parts = new(StringComparer.Ordinal);

    public FilterKey Add(string name, string? value)
    {
        if (value is not null) _parts[name] = value;
        return this;
    }

    public FilterKey AddSet(string name, IEnumerable<string> values)
    {
        var set = values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (set.Length > 0) _parts[name] = set;
        return this;
    }

    public string Build() => JsonSerializer.Serialize(_parts);
}

/// <summary>A list endpoint's sort: the key expression, its SQL type, its direction and the id tiebreak column.</summary>
public sealed record SortSpec(string KeySql, string KeyCast, bool Descending, string IdSql = "id");

/// <summary>Keyset pagination SQL. Ties on the key are always broken by id ascending, whatever the key direction.</summary>
public static class Keyset
{
    public static string Predicate(SortSpec sort) =>
        $"({sort.KeySql} {(sort.Descending ? "<" : ">")} @after_key::{sort.KeyCast}"
        + $" OR ({sort.KeySql} = @after_key::{sort.KeyCast} AND {sort.IdSql} > @after_id))";

    public static string OrderBy(SortSpec sort) =>
        $"{sort.KeySql} {(sort.Descending ? "DESC" : "ASC")}, {sort.IdSql} ASC";

}

/// <summary>A page of a paginated list (PAGE-1).</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>One list request: which endpoint, its effective filters, its sort, and the paging parameters.</summary>
public sealed record PageRequest(string Endpoint, FilterKey Filters, SortSpec Sort, int Limit, string? Cursor);

/// <summary>
/// Server-side cursors (§9). A cursor is the random id of a stored row recording the endpoint, the effective
/// filters and the last item's sort key. Anything else, including a tampered id, is an invalid cursor.
/// </summary>
public sealed partial class Pager(AppClock clock)
{
    /// <summary>
    /// Runs a keyset query: <c>SELECT {columnsSql} FROM {fromSql} WHERE {conditions} ORDER BY sort, id</c>.
    /// The sort key and id of each row are selected as well, as text, so that the cursor stores exactly the
    /// values the database compares. The caller has already validated the request (GEN-8 step 7), so the cursor
    /// check here is step 8.
    /// </summary>
    public async Task<Page<T>> FetchAsync<T>(
        NpgsqlConnection conn,
        PageRequest request,
        string columnsSql,
        string fromSql,
        IEnumerable<string> conditions,
        IEnumerable<(string Name, object? Value)> args,
        Func<NpgsqlDataReader, T> read)
    {
        var filterKey = request.Filters.Build();
        var where = conditions.ToList();
        var parameters = args.ToList();

        if (request.Cursor is not null)
        {
            var (afterKey, afterId) = await ResolveAsync(conn, request.Cursor, request.Endpoint, filterKey);
            where.Add(Keyset.Predicate(request.Sort));
            parameters.Add(("after_key", afterKey));
            parameters.Add(("after_id", afterId));
        }

        parameters.Add(("limit", request.Limit + 1));
        var sql = $"SELECT {columnsSql}, ({request.Sort.KeySql})::text AS page_key, {request.Sort.IdSql} AS page_id FROM {fromSql}"
            + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where.Select(c => $"({c})")) : "")
            + " ORDER BY " + Keyset.OrderBy(request.Sort)
            + " LIMIT @limit";

        var items = new List<T>();
        var keys = new List<(string Key, string Id)>();
        await using (var reader = await conn.Sql(sql, null, [.. parameters]).ExecuteReaderAsync())
            while (await reader.ReadAsync())
            {
                items.Add(read(reader));
                keys.Add((reader.GetString(reader.GetOrdinal("page_key")), reader.GetString(reader.GetOrdinal("page_id"))));
            }

        if (items.Count <= request.Limit) return new Page<T>(items, null);

        items.RemoveAt(items.Count - 1);
        var (lastKey, lastId) = keys[request.Limit - 1];
        var cursor = await IssueAsync(conn, request.Endpoint, filterKey, lastKey, lastId);
        return new Page<T>(items, cursor);
    }

    private static async Task<(string Key, string Id)> ResolveAsync(
        NpgsqlConnection conn, string cursor, string endpoint, string filterKey)
    {
        if (!CursorShape().IsMatch(cursor)) throw Problems.InvalidCursor();

        await using var reader = await conn.Sql(
                "SELECT endpoint, filter_key, last_key, last_id FROM page_cursors WHERE id = @id", null, ("id", cursor))
            .ExecuteReaderAsync();
        if (!await reader.ReadAsync()
            || reader.GetString(0) != endpoint
            || reader.GetString(1) != filterKey)
            throw Problems.InvalidCursor();
        return (reader.GetString(2), reader.GetString(3));
    }

    private async Task<string> IssueAsync(
        NpgsqlConnection conn, string endpoint, string filterKey, string lastKey, string lastId)
    {
        // Reuse the cursor of an identical boundary (see Migrations/0003). Two concurrent first requests may each
        // insert one; both cursors work, so that race needs no lock.
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        return (await conn.ScalarAsync<string>("""
            WITH b AS (
                SELECT sha256(convert_to(concat_ws(E'\n', @endpoint, @filterKey, @lastKey, @lastId), 'UTF8')) AS boundary),
            existing AS (
                SELECT c.id FROM page_cursors c, b WHERE c.boundary = b.boundary ORDER BY c.id LIMIT 1),
            inserted AS (
                INSERT INTO page_cursors (id, endpoint, filter_key, last_key, last_id, created_at, boundary)
                SELECT @id, @endpoint, @filterKey, @lastKey, @lastId, @now, b.boundary FROM b
                WHERE NOT EXISTS (SELECT 1 FROM existing)
                RETURNING id)
            SELECT id FROM existing UNION ALL SELECT id FROM inserted
            """, null, ("id", id), ("endpoint", endpoint), ("filterKey", filterKey), ("lastKey", lastKey),
            ("lastId", lastId), ("now", clock.Now)))!;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9._~-]{16,512}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CursorShape();
}
