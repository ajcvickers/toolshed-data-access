using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Data;

public static class Bootstrap
{
    /// <summary>AUTH-2: creates the built-in admin whenever the database holds no members.</summary>
    public static async Task EnsureAdminAsync(ToolshedDb db, string? adminKey, DateTimeOffset now)
    {
        if (await db.Members.AnyAsync()) return;
        if (string.IsNullOrEmpty(adminKey))
            throw new InvalidOperationException("ADMIN_API_KEY must be set to create the built-in admin.");

        db.Members.Add(new Member
        {
            Id = Ids.New(),
            Email = "admin@toolshed.local",
            EmailLower = "admin@toolshed.local",
            DisplayName = "Administrator",
            DisplayNameLower = "administrator",
            Role = Role.Admin,
            Status = MemberStatus.Active,
            IsBuiltIn = true,
            ApiKeyHash = ApiKeys.Hash(adminKey),
            CreatedAt = now,
        });
        await db.SaveChangesAsync();
    }
}
