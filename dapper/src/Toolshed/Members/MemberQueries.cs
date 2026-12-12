using Dapper;
using Npgsql;
using Toolshed.Infrastructure;

namespace Toolshed.Members;

/// <summary>The <c>GET /members</c> filters (MEM-6), as the list query takes them.</summary>
public sealed record MemberSearch(IReadOnlyList<string>? Roles, IReadOnlyList<string>? Statuses, string? Q);

/// <summary>The SQL for <c>members</c>.</summary>
public static class MemberQueries
{
    /// <summary>Selects <see cref="MemberRow"/> columns from <c>members m</c>, with the LED-3 balance.</summary>
    public const string SelectMember = """
        select m.id, m.email, m.display_name, m.role, m.status, m.is_builtin_admin, m.created_at,
               coalesce((select sum(l.amount_cents) from ledger_entries l where l.member_id = m.id), 0)::bigint
                   as balance_cents
        from members m
        """;

    public static Task<MemberRow?> FindAsync(NpgsqlConnection connection, string id, NpgsqlTransaction? transaction = null) =>
        !Ids.CouldExist(id)
            ? Task.FromResult<MemberRow?>(null)
            : connection.QuerySingleOrDefaultAsync<MemberRow>($"{SelectMember} where m.id = @id", new { id }, transaction);

    /// <summary>
    /// Locks the member row for the rest of <paramref name="transaction"/>, so concurrent changes to one member
    /// serialize and each sees the previous one's committed result (ETAG-4).
    /// </summary>
    public static Task<MemberRow?> FindForUpdateAsync(NpgsqlConnection connection, string id, NpgsqlTransaction transaction) =>
        !Ids.CouldExist(id)
            ? Task.FromResult<MemberRow?>(null)
            : connection.QuerySingleOrDefaultAsync<MemberRow>(
            $"{SelectMember} where m.id = @id for no key update of m", new { id }, transaction);

    /// <summary>
    /// MEM-6: up to <paramref name="take"/> members after (<paramref name="afterCreatedAt"/>, <paramref name="afterId"/>),
    /// by <c>createdAt</c> then <c>id</c>. A <c>null</c> filter matches everything. <c>Q</c> is matched with strpos on
    /// the lower-cased columns, so every character in it is literal.
    /// </summary>
    public static async Task<List<MemberRow>> ListAsync(
        NpgsqlConnection connection, MemberSearch search, DateTime? afterCreatedAt, string? afterId, int take) =>
        (await connection.QueryAsync<MemberRow>($"""
            {SelectMember}
            where (@roles::text[] is null or m.role = any(@roles::text[]))
              and (@statuses::text[] is null or m.status = any(@statuses::text[]))
              and (@q::text is null or strpos(m.email_lower, @q) > 0 or strpos(m.display_name_lower, @q) > 0)
              and (@afterId::text is null or (m.created_at, m.id) > (@afterCreatedAt, @afterId))
            order by m.created_at, m.id
            limit @take
            """,
            new
            {
                roles = search.Roles?.ToArray(),
                statuses = search.Statuses?.ToArray(),
                q = search.Q is null ? null : TextRules.Lower(search.Q),
                afterCreatedAt,
                afterId,
                take,
            })).ToList();

    /// <summary>Inserts <paramref name="member"/> with the hash of its API key.</summary>
    public static Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, MemberRow member, byte[] apiKeyHash) =>
        connection.ExecuteAsync("""
            insert into members (id, email, email_lower, display_name, display_name_lower, role, status,
                                 is_builtin_admin, api_key_hash, created_at)
            values (@Id, @Email, @EmailLower, @DisplayName, @DisplayNameLower, @Role, @Status, @IsBuiltinAdmin, @ApiKeyHash,
                    @CreatedAt)
            """,
            new
            {
                member.Id,
                member.Email,
                EmailLower = TextRules.Lower(member.Email),
                member.DisplayName,
                DisplayNameLower = TextRules.Lower(member.DisplayName),
                member.Role,
                member.Status,
                member.IsBuiltinAdmin,
                ApiKeyHash = apiKeyHash,
                member.CreatedAt,
            },
            transaction);

    /// <summary>Sets the member's <c>displayName</c>, <c>role</c> and <c>status</c> (MEM-7).</summary>
    public static Task UpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string id, string displayName, string role, string status) =>
        connection.ExecuteAsync("""
            update members
            set display_name = @displayName, display_name_lower = @displayNameLower, role = @role, status = @status
            where id = @id
            """,
            new { id, displayName, displayNameLower = TextRules.Lower(displayName), role, status },
            transaction);

    /// <summary>Replaces the member's API key hash; the old key stops working when this commits (MEM-8).</summary>
    public static Task UpdateApiKeyHashAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string id, byte[] apiKeyHash) =>
        connection.ExecuteAsync(
            "update members set api_key_hash = @apiKeyHash where id = @id", new { id, apiKeyHash }, transaction);
}
