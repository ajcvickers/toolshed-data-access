using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>A member row as the handlers need it.</summary>
public sealed record MemberRow(
    string Id,
    string Email,
    string DisplayName,
    string Role,
    string Status,
    long BalanceCents,
    DateTimeOffset CreatedAt,
    int Version,
    bool IsBuiltinAdmin)
{
    public string ETag => ETags.Format(Id, Version);

    public MemberResponse ToResponse() => new(Id, Email, DisplayName, Role, Status, BalanceCents, CreatedAt);
}

public static class MemberQueries
{
    /// <summary>The member columns plus the balance, which is always computed from the ledger (LED-3).</summary>
    public const string Columns = """
        m.id, m.email, m.display_name, m.role, m.status, m.created_at, m.version, m.is_builtin_admin,
        coalesce((SELECT sum(l.amount_cents) FROM ledger_entries l WHERE l.member_id = m.id), 0)::bigint AS balance_cents
        """;

    public const string From = "members m";

    public const string EmailUniqueIndex = "members_email_unique";

    public static async Task<MemberRow?> GetAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, string id, bool forUpdate = false)
    {
        await using var reader = await conn.Sql(
                $"SELECT {Columns} FROM {From} WHERE m.id = @id" + (forUpdate ? " FOR NO KEY UPDATE OF m" : ""), tx, ("id", id))
            .ExecuteReaderAsync();
        return await reader.ReadAsync() ? Read(reader) : null;
    }

    /// <summary>MEM-1: inserts an active member. A duplicate email fails on <see cref="EmailUniqueIndex"/>.</summary>
    public static async Task InsertAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, MemberRow member, string apiKeyHash) =>
        await conn.ExecAsync("""
            INSERT INTO members (id, email, display_name, role, status, api_key_hash, is_builtin_admin, version, created_at)
            VALUES (@id, @email, @displayName, @role, @status, @hash, @builtin, @version, @createdAt)
            """, tx, ("builtin", member.IsBuiltinAdmin), ("id", member.Id), ("email", member.Email), ("displayName", member.DisplayName),
            ("role", member.Role), ("status", member.Status), ("hash", apiKeyHash), ("version", member.Version),
            ("createdAt", member.CreatedAt));

    /// <summary>MEM-7: writes the editable properties and the version.</summary>
    public static async Task UpdateAsync(NpgsqlConnection conn, NpgsqlTransaction tx, MemberRow member) =>
        await conn.ExecAsync("""
            UPDATE members SET display_name = @displayName, role = @role, status = @status, version = @version
            WHERE id = @id
            """, tx, ("displayName", member.DisplayName), ("role", member.Role), ("status", member.Status),
            ("version", member.Version), ("id", member.Id));

    /// <summary>MEM-8: replaces the key; the old one stops working at once.</summary>
    public static async Task SetApiKeyHashAsync(NpgsqlConnection conn, string id, string apiKeyHash) =>
        await conn.ExecAsync("UPDATE members SET api_key_hash = @hash WHERE id = @id", null, ("hash", apiKeyHash), ("id", id));

    public static MemberRow Read(NpgsqlDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("id")),
        reader.GetString(reader.GetOrdinal("email")),
        reader.GetString(reader.GetOrdinal("display_name")),
        reader.GetString(reader.GetOrdinal("role")),
        reader.GetString(reader.GetOrdinal("status")),
        reader.GetInt64(reader.GetOrdinal("balance_cents")),
        reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("created_at")),
        reader.GetInt32(reader.GetOrdinal("version")),
        reader.GetBoolean(reader.GetOrdinal("is_builtin_admin")));
}

public static class MemberVisibility
{
    /// <summary>Loads a member named in the path: 404 if missing, or if a member-role caller names someone else (AUTH-5).</summary>
    public static async Task<MemberRow> LoadAsync(
        NpgsqlConnection conn, Caller caller, string id, NpgsqlTransaction? tx = null, bool forUpdate = false)
    {
        if (caller.CannotSee(id)) throw Problems.NotFound();
        return await MemberQueries.GetAsync(conn, tx, id, forUpdate) ?? throw Problems.NotFound();
    }
}
