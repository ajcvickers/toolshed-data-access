using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Toolshed.Api.Infrastructure;

/// <summary>Server-generated opaque IDs (GEN-3): 32 lower-case hex characters.</summary>
public static class Ids
{
    public static string New() => Guid.CreateVersion7().ToString("N");
}

/// <summary>API keys (AUTH-1): 43 URL-safe characters; only their SHA-256 hash is stored.</summary>
public static class ApiKeys
{
    public static string Generate() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}

/// <summary>
/// Strong ETags derived from a resource's id and version (ETAG-1). The id keeps one resource's ETag from ever
/// matching another's, since every resource starts at version 1.
/// </summary>
public static class ETags
{
    public static string For(string id, int version) => $"\"{id}-{version}\"";
}
