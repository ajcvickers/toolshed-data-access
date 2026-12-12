using Npgsql;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Members;

/// <summary>MEM-1: creating a member, who is issued an API key.</summary>
public static class Enrollment
{
    /// <summary>
    /// Inserts an <c>active</c> member with <paramref name="role"/> (default <c>member</c>) and a new API key, and returns
    /// both. A duplicate email gives 409 <c>duplicate-email</c> (MEM-2), also for concurrent creates (GEN-17): the unique
    /// index on the lower-cased email decides.
    /// </summary>
    public static async Task<(MemberRow Member, string ApiKey)> EnrollAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string email, string displayName, string? role, DateTime now)
    {
        var apiKey = ApiKeys.Generate();
        var member = new MemberRow
        {
            Id = Ids.New(),
            Email = email,
            DisplayName = displayName,
            Role = role ?? RoleNames.ToWire(Role.Member),
            Status = "active",
            IsBuiltinAdmin = false,
            CreatedAt = now,
            BalanceCents = 0,
        };
        try
        {
            await MemberQueries.InsertAsync(connection, transaction, member, ApiKeys.Hash(apiKey));
        }
        catch (PostgresException e) when (e is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "members_email_lower_key" })
        {
            throw Problem.DuplicateEmail();
        }
        return (member, apiKey);
    }
}
