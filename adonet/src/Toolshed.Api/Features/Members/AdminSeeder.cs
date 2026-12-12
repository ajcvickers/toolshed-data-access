using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>AUTH-2: creates the built-in admin whenever the database holds no members.</summary>
public static class AdminSeeder
{
    public static async Task EnsureAdminAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string adminKey, DateTimeOffset now)
    {
        await conn.ExecAsync("LOCK TABLE members IN EXCLUSIVE MODE", tx);
        await conn.ExecAsync("""
            INSERT INTO members (id, email, display_name, role, status, api_key_hash, is_builtin_admin, version, created_at)
            SELECT @id, 'admin@toolshed.local', 'Administrator', 'admin', 'active', @hash, true, 1, @now
            WHERE NOT EXISTS (SELECT 1 FROM members)
            """, tx, ("id", Ids.NewId()), ("hash", Ids.HashKey(adminKey)), ("now", now));
    }
}
