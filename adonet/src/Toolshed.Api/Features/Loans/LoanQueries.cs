using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Loans;

/// <summary>The stored loan columns the write paths need.</summary>
public sealed record LoanRow(
    string Id, string ToolId, string MemberId, string? ReservationId, DateOnly DueDate, long DailyFeeCents, string Status);

public static class LoanQueries
{
    public const string Columns = """
        l.id, l.reservation_id, l.checkout_date, l.due_date, l.returned_date, l.return_condition, l.daily_fee_cents,
        l.deposit_cents, l.deposit_status, l.status, l.tool_id, t.asset_tag, t.name AS tool_name, l.member_id,
        m.display_name
        """;

    public const string From = "loans l JOIN tools t ON t.id = l.tool_id JOIN members m ON m.id = l.member_id";

    public static async Task<LoanResponse?> GetAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string id)
    {
        await using var reader = await conn.Sql($"SELECT {Columns} FROM {From} WHERE l.id = @id", tx, ("id", id))
            .ExecuteReaderAsync();
        return await reader.ReadAsync() ? Read(reader) : null;
    }

    /// <summary>Loads a loan named in the path: 404 if missing or another member's (AUTH-5).</summary>
    public static async Task<LoanResponse> LoadVisibleAsync(NpgsqlConnection conn, Caller caller, string id)
    {
        var loan = await GetAsync(conn, null, id);
        if (loan is null || caller.CannotSee(loan.Member.Id)) throw Problems.NotFound();
        return loan;
    }

    public static async Task<LoanRow> LockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string id)
    {
        await using var reader = await conn.Sql("""
                SELECT id, tool_id, member_id, reservation_id, due_date, daily_fee_cents, status
                FROM loans WHERE id = @id FOR NO KEY UPDATE
                """, tx, ("id", id)).ExecuteReaderAsync();
        if (!await reader.ReadAsync()) throw Problems.NotFound();
        return new LoanRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Get<string>("reservation_id"),
            reader.GetFieldValue<DateOnly>(4), reader.GetInt64(5), reader.GetString(6));
    }

    /// <summary>LOAN-2: inserts an active loan holding the deposit.</summary>
    public static async Task InsertAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string id, string toolId, string memberId, string? reservationId,
        DateOnly checkoutDate, DateOnly dueDate, long dailyFeeCents, long depositCents) =>
        await conn.ExecAsync("""
            INSERT INTO loans (id, tool_id, member_id, reservation_id, checkout_date, due_date, daily_fee_cents,
                               deposit_cents, deposit_status, status)
            VALUES (@id, @toolId, @memberId, @reservationId, @checkout, @due, @fee, @deposit, @held, @active)
            """, tx, ("id", id), ("toolId", toolId), ("memberId", memberId), ("reservationId", reservationId),
            ("checkout", checkoutDate), ("due", dueDate), ("fee", dailyFeeCents), ("deposit", depositCents),
            ("held", DepositStatuses.Held), ("active", LoanStatuses.Active));

    /// <summary>LOAN-4: records the return.</summary>
    public static async Task MarkReturnedAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string id, DateOnly returnedDate, string condition, string depositStatus) =>
        await conn.ExecAsync("""
            UPDATE loans
            SET status = @returned, returned_date = @date, return_condition = @condition, deposit_status = @deposit
            WHERE id = @id
            """, tx, ("returned", LoanStatuses.Returned), ("date", returnedDate), ("condition", condition),
            ("deposit", depositStatus), ("id", id));

    public static LoanResponse Read(NpgsqlDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("id")),
        new ToolSummary(
            reader.GetString(reader.GetOrdinal("tool_id")),
            reader.GetString(reader.GetOrdinal("asset_tag")),
            reader.GetString(reader.GetOrdinal("tool_name"))),
        new MemberSummary(
            reader.GetString(reader.GetOrdinal("member_id")),
            reader.GetString(reader.GetOrdinal("display_name"))),
        reader.Get<string>("reservation_id"),
        reader.GetFieldValue<DateOnly>(reader.GetOrdinal("checkout_date")),
        reader.GetFieldValue<DateOnly>(reader.GetOrdinal("due_date")),
        reader.Get<DateOnly?>("returned_date"),
        reader.Get<string>("return_condition"),
        reader.GetInt64(reader.GetOrdinal("daily_fee_cents")),
        reader.GetInt64(reader.GetOrdinal("deposit_cents")),
        reader.GetString(reader.GetOrdinal("deposit_status")),
        reader.GetString(reader.GetOrdinal("status")));
}
