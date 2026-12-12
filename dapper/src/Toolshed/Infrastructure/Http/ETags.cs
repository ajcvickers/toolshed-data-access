using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Infrastructure.Http;

/// <summary>Strong entity tags for members and tools (§8).</summary>
public static class ETags
{
    /// <summary>
    /// A strong ETag derived from the given representation values: it changes exactly when one of them changes (ETAG-1).
    /// The values are hashed as a JSON array, so no choice of text in one value can mimic a boundary between values.
    /// </summary>
    public static string Compute(params object?[] parts)
    {
        var values = parts.Select(part => part switch
        {
            null or string => part,
            IEnumerable<string> items => items.ToArray(),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => part.ToString(),
        }).ToArray();
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values));
        return $"\"{Base64Url.EncodeToString(hash.AsSpan(0, 16))}\"";
    }

    /// <summary>
    /// ETAG-3: true only when <c>If-None-Match</c> is exactly one strong ETag equal to <paramref name="current"/>
    /// (surrounding whitespace ignored). <c>*</c>, lists and weak tags never match.
    /// </summary>
    public static bool MatchesIfNoneMatch(HttpRequest request, string current) =>
        request.Headers.IfNoneMatch is [{ } value] && value.Trim() == current;

    /// <summary>
    /// ETAG-2: a missing or empty <c>If-Match</c> gives 428; anything but the exact current strong ETag
    /// (including <c>*</c>, lists and weak tags) gives 412.
    /// </summary>
    public static void RequireIfMatch(HttpRequest request, string current)
    {
        var values = request.Headers.IfMatch;
        if (values.All(string.IsNullOrWhiteSpace))
        {
            throw Problem.PreconditionRequired();
        }
        if (values is not [{ } value] || value.Trim() != current)
        {
            throw Problem.PreconditionFailed();
        }
    }
}
