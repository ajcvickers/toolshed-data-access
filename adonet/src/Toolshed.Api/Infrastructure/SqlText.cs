namespace Toolshed.Api.Infrastructure;

/// <summary>
/// SQL for the GEN-10 string rules. <c>pg_c_utf8</c> lower() is the Unicode simple lower-case mapping;
/// <c>COLLATE "C"</c> compares by code point.
/// </summary>
public static class SqlText
{
    /// <summary>Case-insensitive, literal substring match of a text parameter (no LIKE, so nothing to escape).</summary>
    public static string Contains(string column, string parameter) =>
        $"strpos(lower({column} COLLATE pg_c_utf8), lower(@{parameter}::text COLLATE pg_c_utf8)) > 0";

    /// <summary>A case-insensitive sort key that orders by code point.</summary>
    public static string LowerSortKey(string column) => $"lower({column} COLLATE pg_c_utf8) COLLATE \"C\"";
}
