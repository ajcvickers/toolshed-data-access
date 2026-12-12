using Toolshed.Infrastructure.Json;

namespace Toolshed.Infrastructure.Idempotency;

/// <summary>IDEM-1: the <c>Idempotency-Key</c> header, a string of 1–100 characters in 0x21–0x7E.</summary>
public static class IdempotencyKey
{
    public const string Header = "Idempotency-Key";

    /// <summary>The key, or <c>null</c> when the header is absent or invalid (an invalid one disables idempotency).</summary>
    public static string? ReadValid(HttpRequest request) =>
        request.Headers.TryGetValue(Header, out var values) && values.Count == 1 && IsValid(values[0]) ? values[0] : null;

    /// <summary>
    /// Adds the header's validation error, if it is present and invalid, so it is reported with the body's errors (GEN-7).
    /// Called by every endpoint that carries <see cref="Idempotent"/>, where it creates its <see cref="ValidationErrors"/>.
    /// </summary>
    public static void AddHeaderError(HttpContext http, ValidationErrors errors)
    {
        if (http.Request.Headers.ContainsKey(Header) && ReadValid(http.Request) is null)
        {
            errors.Add(Header, "must be 1 to 100 characters from 0x21 to 0x7E");
        }
    }

    private static bool IsValid(string? key) =>
        key is { Length: >= 1 and <= 100 } && key.All(c => c is >= (char)0x21 and <= (char)0x7E);
}
