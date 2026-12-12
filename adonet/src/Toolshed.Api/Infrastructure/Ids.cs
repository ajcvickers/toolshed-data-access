using System.Security.Cryptography;
using System.Text;

namespace Toolshed.Api.Infrastructure;

/// <summary>Server-generated identifiers and API keys (GEN-3, AUTH-1).</summary>
public static class Ids
{
    /// <summary>32 lowercase hex characters; URL-safe and time-ordered.</summary>
    public static string NewId() => Guid.CreateVersion7().ToString("N");

    /// <summary>43 base64url characters from 32 random bytes.</summary>
    public static string NewApiKey() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>API keys are stored only as their SHA-256 hash.</summary>
    public static string HashKey(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
