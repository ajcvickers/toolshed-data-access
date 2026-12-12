using Dapper;
using Npgsql;
using Toolshed.Infrastructure;

namespace Toolshed.Loans;

/// <summary>
/// The LOAN-6 list filters as SQL parameters. A <c>null</c> filter matches everything. <see cref="OwnerId"/> limits a
/// member-role caller to their own loans; <see cref="OnlyOverdue"/> keeps active loans past their due date.
/// </summary>
public sealed record LoanSearch(
    string? OwnerId, string? MemberId, string? ToolId, IReadOnlyList<string>? Statuses, bool OnlyOverdue);

/// <summary>The SQL for <c>loans</c>.</summary>
public static class LoanQueries
{
    /// <summary>Selects <see cref="LoanRow"/> columns from <c>loans l</c> joined to its tool <c>t</c> and member <c>m</c>.</summary>
    public const string SelectLoan = """
        select l.id, l.tool_id, t.asset_tag as tool_asset_tag, t.name as tool_name, l.member_id,
               m.display_name as member_display_name, l.reservation_id, l.checkout_date, l.due_date, l.returned_date,
               l.return_condition, l.daily_fee_cents, l.deposit_cents, l.deposit_status, l.status
        from loans l
        join tools t on t.id = l.tool_id
        join members m on m.id = l.member_id
        """;

    public static Task<LoanRow?> FindAsync(NpgsqlConnection connection, string id, NpgsqlTransaction? transaction = null) =>
        !Ids.CouldExist(id)
            ? Task.FromResult<LoanRow?>(null)
            : connection.QuerySingleOrDefaultAsync<LoanRow>($"{SelectLoan} where l.id = @id", new { id }, transaction);

    /// <summary>Locks the loan row (not its tool or member) for the rest of <paramref name="transaction"/> (LOAN-4).</summary>
    public static Task<LoanRow?> FindForUpdateAsync(NpgsqlConnection connection, string id, NpgsqlTransaction transaction) =>
        !Ids.CouldExist(id)
            ? Task.FromResult<LoanRow?>(null)
            : connection.QuerySingleOrDefaultAsync<LoanRow>(
            $"{SelectLoan} where l.id = @id for no key update of l", new { id }, transaction);

    /// <summary>
    /// LOAN-6: up to <paramref name="take"/> loans matching <paramref name="search"/> as of <paramref name="today"/>, by
    /// <c>checkoutDate</c> descending then <c>id</c>, after (<paramref name="afterCheckoutDate"/>, <paramref name="afterId"/>)
    /// when there is a cursor.
    /// </summary>
    public static async Task<List<LoanRow>> ListAsync(
        NpgsqlConnection connection, LoanSearch search, DateOnly today, DateOnly? afterCheckoutDate, string? afterId, int take) =>
        // An ID filter that can't name a resource matches nothing (RES-10, LOAN-6); it never reaches SQL.
        !(search.MemberId is null || Ids.CouldExist(search.MemberId)) || !(search.ToolId is null || Ids.CouldExist(search.ToolId))
            ? []
            : (await connection.QueryAsync<LoanRow>($"""
            {SelectLoan}
            where (@ownerId::text is null or l.member_id = @ownerId)
              and (@memberId::text is null or l.member_id = @memberId)
              and (@toolId::text is null or l.tool_id = @toolId)
              and (@statuses::text[] is null or l.status = any(@statuses::text[]))
              and (not @onlyOverdue or (l.status = 'active' and l.due_date < @today))
              and (@afterId::text is null
                   or l.checkout_date < @afterCheckoutDate
                   or (l.checkout_date = @afterCheckoutDate and l.id > @afterId))
            order by l.checkout_date desc, l.id
            limit @take
            """,
            new
            {
                ownerId = search.OwnerId,
                memberId = search.MemberId,
                toolId = search.ToolId,
                statuses = search.Statuses?.ToArray(),
                onlyOverdue = search.OnlyOverdue,
                today,
                afterCheckoutDate,
                afterId,
                take,
            })).ToList();

    /// <summary>Inserts a new active loan with its deposit held (LOAN-2).</summary>
    public static Task InsertAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string id, string toolId, string memberId,
        string? reservationId, DateOnly checkoutDate, DateOnly dueDate, long dailyFeeCents, long depositCents) =>
        connection.ExecuteAsync("""
            insert into loans (id, tool_id, member_id, reservation_id, checkout_date, due_date, daily_fee_cents,
                               deposit_cents, deposit_status, status)
            values (@id, @toolId, @memberId, @reservationId, @checkoutDate, @dueDate, @dailyFeeCents, @depositCents,
                    'held', 'active')
            """,
            new { id, toolId, memberId, reservationId, checkoutDate, dueDate, dailyFeeCents, depositCents },
            transaction);

    /// <summary>Whether the tool has an active loan.</summary>
    public static Task<bool> ToolHasActiveLoanAsync(NpgsqlConnection connection, string toolId, NpgsqlTransaction transaction) =>
        connection.ExecuteScalarAsync<bool>(
            "select exists (select 1 from loans where tool_id = @toolId and status = 'active')", new { toolId }, transaction);

    /// <summary>LOAN-4: marks the loan returned on <paramref name="today"/> in <paramref name="condition"/>, settling its deposit.</summary>
    public static Task MarkReturnedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string id, DateOnly today, string condition,
        string depositStatus) =>
        connection.ExecuteAsync("""
            update loans
            set status = 'returned', returned_date = @today, return_condition = @condition, deposit_status = @depositStatus
            where id = @id
            """,
            new { id, today, condition, depositStatus },
            transaction);
}
