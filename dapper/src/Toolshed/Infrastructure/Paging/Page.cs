namespace Toolshed.Infrastructure.Paging;

/// <summary>PAGE-1: one page of a paginated list.</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

public static class Page
{
    /// <summary>
    /// Builds a page from rows fetched with <c>limit + 1</c>: the extra row only shows that more items follow, so
    /// <c>nextCursor</c> is null exactly when there are none (PAGE-1).
    /// </summary>
    public static async Task<Page<T>> FromAsync<TRow, T>(
        IReadOnlyList<TRow> rows, int limit, Func<TRow, T> toItem, Func<TRow, Task<string>> cursorAfter)
    {
        var items = rows.Take(limit).ToList();
        var nextCursor = rows.Count > limit ? await cursorAfter(items[^1]) : null;
        return new Page<T>(items.Select(toItem).ToList(), nextCursor);
    }
}
