using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Infrastructure.Paging;

/// <summary>
/// Opaque, signed pagination cursors (PAGE-1, PAGE-3). A cursor carries the sort-key values of the last item served,
/// followed by an HMAC that also covers the endpoint and its effective filters. The filters are signed but not carried,
/// so the cursor stays short whatever the filters are, and a cursor used with other filters or on another endpoint fails
/// verification. The key lives in <c>app_state</c>, so cursors stay valid across restarts.
/// <para>
/// Sort keys that would make the cursor longer than 512 characters are stored in <c>cursor_anchors</c>, and the cursor
/// carries their SHA-256 instead (signed the same way).
/// </para>
/// </summary>
public sealed partial class CursorCodec(NpgsqlDataSource dataSource, byte[]? key = null)
{
    private const int MaxLength = 512;
    private const int MacLength = 16;

    // Marks an anchored payload. An inline payload is a JSON array, so it always starts with '['.
    private const byte AnchorMarker = 0;

    // Non-ASCII stays as UTF-8 bytes (not \u escapes) to keep cursors short; the JSON is never embedded in HTML.
    private static readonly JsonSerializerOptions KeyJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private byte[]? _key = key;

    /// <summary>Loads the signing key from <c>app_state</c>. Called once at startup.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        _key = await connection.QuerySingleAsync<byte[]>("select cursor_key from app_state where id = 1");
    }

    /// <summary>
    /// A cursor positioned after an item with <paramref name="sortKeys"/>. <paramref name="filters"/> must hold the
    /// effective filters only (PAGE-3): defaults and absent values as <c>null</c>, repeatable values sorted and distinct.
    /// Pass the list's own filters record (for example <c>MemberListFilters</c>), including the caller's scope where the
    /// list depends on who is asking.
    /// </summary>
    public async Task<string> EncodeAsync(
        string endpoint, object filters, IReadOnlyList<string> sortKeys, CancellationToken cancellationToken = default)
    {
        var keys = JsonSerializer.SerializeToUtf8Bytes(sortKeys, KeyJson);
        var cursor = Seal(endpoint, filters, keys);
        if (cursor.Length <= MaxLength)
        {
            return cursor;
        }

        var digest = SHA256.HashData(keys);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(
            "insert into cursor_anchors (digest, sort_keys) values (@digest, @keys) on conflict do nothing",
            new { digest, keys });
        return Seal(endpoint, filters, [AnchorMarker, .. digest]);
    }

    /// <summary>The sort keys of a cursor this codec issued for the same endpoint and filters, or 400 <c>invalid-cursor</c>.</summary>
    public async Task<IReadOnlyList<string>> DecodeAsync(
        string endpoint, object filters, string cursor, CancellationToken cancellationToken = default)
    {
        var payload = Open(endpoint, filters, cursor);
        if (payload[0] == AnchorMarker)
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            payload = await connection.QuerySingleOrDefaultAsync<byte[]>(
                    "select sort_keys from cursor_anchors where digest = @digest", new { digest = payload[1..] })
                ?? throw Problem.InvalidCursor(); // issued before a reset
        }
        return JsonSerializer.Deserialize<string[]>(payload) ?? throw Problem.InvalidCursor();
    }

    private string Seal(string endpoint, object filters, byte[] payload) =>
        Base64Url.EncodeToString([.. payload, .. Mac(endpoint, filters, payload)]);

    /// <summary>The verified payload of <paramref name="cursor"/>, or 400 <c>invalid-cursor</c>.</summary>
    private byte[] Open(string endpoint, object filters, string cursor)
    {
        if (!CursorPattern().IsMatch(cursor))
        {
            throw Problem.InvalidCursor();
        }
        byte[] bytes;
        try
        {
            bytes = Base64Url.DecodeFromChars(cursor);
        }
        catch (FormatException)
        {
            // Not base64url, for example a length of 4n + 1 or stray bits in the last character.
            throw Problem.InvalidCursor();
        }
        if (bytes.Length <= MacLength)
        {
            throw Problem.InvalidCursor();
        }
        var payload = bytes[..^MacLength];
        if (!CryptographicOperations.FixedTimeEquals(bytes.AsSpan(bytes.Length - MacLength), Mac(endpoint, filters, payload)))
        {
            throw Problem.InvalidCursor();
        }
        return payload;
    }

    // The MAC covers this version, so a change to how filters are signed invalidates older cursors instead of misreading them.
    private static readonly byte[] Version = "toolshed-cursor-v1"u8.ToArray();

    // Filters are records named for their list; they are signed with camelCase names, as the query parameters are spelled.
    private static readonly JsonSerializerOptions FilterJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private byte[] Mac(string endpoint, object filters, byte[] payload)
    {
        var key = _key ?? throw new InvalidOperationException("The cursor key has not been loaded.");
        // The endpoint is constant text and the filters are JSON (which escapes U+0000), so the zero separators are unambiguous.
        byte[] message =
            [.. Version, 0, .. Encoding.UTF8.GetBytes(endpoint), 0, .. JsonSerializer.SerializeToUtf8Bytes(filters, FilterJson), 0, .. payload];
        return HMACSHA256.HashData(key, message)[..MacLength];
    }

    // PAGE-1: 16 to 512 characters. Base64url uses a subset of the ID characters; any other character is not ours.
    [GeneratedRegex("^[A-Za-z0-9_-]{16,512}\\z")]
    private static partial Regex CursorPattern();
}
