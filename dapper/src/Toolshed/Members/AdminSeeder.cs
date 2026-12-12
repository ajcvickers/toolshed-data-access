using Dapper;
using Npgsql;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Auth;

namespace Toolshed.Members;

/// <summary>AUTH-2: the built-in admin, created whenever the database holds no members.</summary>
public static class AdminSeeder
{
    public const string Email = "admin@toolshed.local";
    public const string DisplayName = "Administrator";

    // Serializes concurrent seeding (two servers starting, or a start racing a reset).
    private const long AdvisoryLockKey = 0x70_01_AD_01;

    /// <summary>The admin key for the next seeding: the value of ADMIN_API_KEY at that moment (AUTH-2).</summary>
    public static string AdminKeyFrom(IConfiguration configuration) =>
        configuration["ADMIN_API_KEY"] is { Length: > 0 } key
            ? key
            : throw new InvalidOperationException("ADMIN_API_KEY is not set.");

    public static async Task SeedIfEmptyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string adminKey, DateTime now)
    {
        await connection.ExecuteAsync("select pg_advisory_xact_lock(@AdvisoryLockKey)", new { AdvisoryLockKey }, transaction);
        await connection.ExecuteAsync("""
            insert into members (id, email, email_lower, display_name, display_name_lower, role, status, is_builtin_admin,
                                 api_key_hash, created_at)
            select @id, @email, @emailLower, @displayName, @displayNameLower, 'admin', 'active', true, @apiKeyHash, @now
            where not exists (select 1 from members)
            """,
            new
            {
                id = Ids.New(),
                email = Email,
                emailLower = TextRules.Lower(Email),
                displayName = DisplayName,
                displayNameLower = TextRules.Lower(DisplayName),
                apiKeyHash = ApiKeys.Hash(adminKey),
                now,
            },
            transaction);
    }
}
