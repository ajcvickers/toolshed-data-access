using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace Toolshed.Api.Data;

public static class ServerSecrets
{
    /// <summary>The named secret, created with random bytes by whichever process asks first.</summary>
    public static async Task<byte[]> LoadOrCreateAsync(ToolshedDb db, string name, int length)
    {
        var candidate = RandomNumberGenerator.GetBytes(length);
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO server_secrets (name, value) VALUES ({name}, {candidate}) ON CONFLICT (name) DO NOTHING");
        return await db.ServerSecrets.Where(s => s.Name == name).Select(s => s.Value).SingleAsync();
    }
}
