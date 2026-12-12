using Dapper;
using Npgsql;
using Toolshed.Infrastructure;

namespace Toolshed.Reservations;

/// <summary>
/// The RES-10 list filters as SQL parameters. A <c>null</c> filter matches everything. <see cref="OwnerId"/> limits a
/// member-role caller to their own reservations.
/// </summary>
public sealed record ReservationSearch(string? OwnerId, string? MemberId, string? ToolId, IReadOnlyList<string>? Statuses);

/// <summary>The SQL for <c>reservations</c>.</summary>
public static class ReservationQueries
{
    /// <summary>Selects <see cref="ReservationRow"/> columns from <c>reservations r</c>.</summary>
    public const string SelectReservation = """
        select r.id, r.tool_id, r.member_id, r.start_date, r.end_date, r.daily_fee_cents, r.status, r.created_at, r.loan_id
        from reservations r
        """;

    public static Task<ReservationRow?> FindAsync(NpgsqlConnection connection, string id) =>
        !Ids.CouldExist(id)
            ? Task.FromResult<ReservationRow?>(null)
            : connection.QuerySingleOrDefaultAsync<ReservationRow>($"{SelectReservation} where r.id = @id", new { id });

    /// <summary>Locks the reservation row for the rest of <paramref name="transaction"/>, so concurrent changes serialize (RES-7).</summary>
    public static Task<ReservationRow?> FindForUpdateAsync(NpgsqlConnection connection, string id, NpgsqlTransaction transaction) =>
        !Ids.CouldExist(id)
            ? Task.FromResult<ReservationRow?>(null)
            : connection.QuerySingleOrDefaultAsync<ReservationRow>(
            $"{SelectReservation} where r.id = @id for no key update", new { id }, transaction);

    /// <summary>
    /// RES-10: up to <paramref name="take"/> reservations matching <paramref name="search"/>, by <c>startDate</c> then
    /// <c>id</c>, after (<paramref name="afterStartDate"/>, <paramref name="afterId"/>) when there is a cursor.
    /// </summary>
    public static async Task<List<ReservationRow>> ListAsync(
        NpgsqlConnection connection, ReservationSearch search, DateOnly? afterStartDate, string? afterId, int take) =>
        // An ID filter that can't name a resource matches nothing (RES-10, LOAN-6); it never reaches SQL.
        !(search.MemberId is null || Ids.CouldExist(search.MemberId)) || !(search.ToolId is null || Ids.CouldExist(search.ToolId))
            ? []
            : (await connection.QueryAsync<ReservationRow>($"""
            {SelectReservation}
            where (@ownerId::text is null or r.member_id = @ownerId)
              and (@memberId::text is null or r.member_id = @memberId)
              and (@toolId::text is null or r.tool_id = @toolId)
              and (@statuses::text[] is null or r.status = any(@statuses::text[]))
              and (@afterId::text is null or (r.start_date, r.id) > (@afterStartDate, @afterId))
            order by r.start_date, r.id
            limit @take
            """,
            new
            {
                ownerId = search.OwnerId,
                memberId = search.MemberId,
                toolId = search.ToolId,
                statuses = search.Statuses?.ToArray(),
                afterStartDate,
                afterId,
                take,
            })).ToList();

    public static Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ReservationRow reservation) =>
        connection.ExecuteAsync("""
            insert into reservations (id, tool_id, member_id, start_date, end_date, daily_fee_cents, status, created_at, loan_id)
            values (@Id, @ToolId, @MemberId, @StartDate, @EndDate, @DailyFeeCents, @Status, @CreatedAt, @LoanId)
            """,
            reservation,
            transaction);

    /// <summary>Sets the reservation's status to <c>cancelled</c> (RES-7).</summary>
    public static Task CancelAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string id) =>
        connection.ExecuteAsync("update reservations set status = 'cancelled' where id = @id", new { id }, transaction);

    /// <summary>LOAN-1: the reservation becomes <c>checked-out</c> with its loan, for good.</summary>
    public static Task MarkCheckedOutAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string id, string loanId) =>
        connection.ExecuteAsync(
            "update reservations set status = 'checked-out', loan_id = @loanId where id = @id", new { loanId, id }, transaction);

    /// <summary>
    /// RES-3 rule 4: the member's active items, <c>reserved</c> reservations (with the same date guard as
    /// <see cref="BlockingIntervals"/>) plus active loans.
    /// </summary>
    public static Task<long> CountActiveItemsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string memberId, DateOnly today) =>
        connection.ExecuteScalarAsync<long>("""
            select (select count(*) from reservations
                    where member_id = @memberId and status = 'reserved' and start_date >= @today)
                 + (select count(*) from loans where member_id = @memberId and status = 'active')
            """,
            new { memberId, today },
            transaction);

    /// <summary>RES-3 rule 5: whether <c>[start, end)</c> overlaps a blocking interval (RES-6) of the tool as of <paramref name="today"/>.</summary>
    public static Task<bool> OverlapsBlockingIntervalAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string toolId, DateOnly start, DateOnly end, DateOnly today) =>
        connection.ExecuteScalarAsync<bool>(
            $"""
            select exists (select 1 from ({BlockingIntervals.Sql}) b
                           where b.tool_id = @toolId and b.start_date < @end and b.end_date > @start)
            """,
            new { toolId, start, end, today },
            transaction);
}
