using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Toolshed.Infrastructure.Auth;

public static class ApiKeys
{
    /// <summary>A new key: 32 base64url characters (192 random bits), within AUTH-1's 16–128 ID characters.</summary>
    public static string Generate() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));

    /// <summary>Keys are stored and looked up only by their SHA-256 hash.</summary>
    public static byte[] Hash(string apiKey) => SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
}
