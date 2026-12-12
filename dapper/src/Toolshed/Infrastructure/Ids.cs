namespace Toolshed.Infrastructure;

/// <summary>Server-generated resource IDs (GEN-3): 32 lower-case hex characters, roughly in creation order.</summary>
public static class Ids
{
    public static string New() => Guid.CreateVersion7().ToString("N");

    /// <summary>
    /// Whether <paramref name="id"/> could name a resource: 1 to 64 characters from GEN-3's ID set. Lookups of anything
    /// else answer "not found" without asking the database, which also keeps text PostgreSQL cannot hold (U+0000) out of
    /// queries.
    /// </summary>
    public static bool CouldExist(string id) =>
        id.Length is >= 1 and <= 64
        && id.All(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '.' or '_' or '~');
}
