using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Reservations;

public static class ReservationQueries
{
    public const string Columns =
        "r.id, r.tool_id, r.member_id, r.start_date, r.end_date, r.daily_fee_cents, r.status, r.created_at, r.loan_id";

    public const string From = "reservations r";

    public static async Task<ReservationResponse?> GetAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, string id, bool forUpdate = false)
    {
        await using var reader = await conn.Sql(
                $"SELECT {Columns} FROM {From} WHERE r.id = @id" + (forUpdate ? " FOR NO KEY UPDATE" : ""), tx, ("id", id))
            .ExecuteReaderAsync();
        return await reader.ReadAsync() ? Read(reader) : null;
    }

    /// <summary>Loads a reservation named in the path: 404 if missing or another member's (AUTH-5).</summary>
    public static async Task<ReservationResponse> LoadVisibleAsync(
        NpgsqlConnection conn, Caller caller, string id, NpgsqlTransaction? tx = null, bool forUpdate = false)
    {
        var reservation = await GetAsync(conn, tx, id, forUpdate);
        if (reservation is null || caller.CannotSee(reservation.MemberId)) throw Problems.NotFound();
        return reservation;
    }

    public static async Task InsertAsync(NpgsqlConnection conn, NpgsqlTransaction tx, ReservationResponse r) =>
        await conn.ExecAsync("""
            INSERT INTO reservations (id, tool_id, member_id, start_date, end_date, daily_fee_cents, status, created_at, loan_id)
            VALUES (@id, @toolId, @memberId, @start, @end, @fee, @status, @createdAt, @loanId)
            """, tx, ("id", r.Id), ("toolId", r.ToolId), ("memberId", r.MemberId), ("start", r.StartDate),
            ("end", r.EndDate), ("fee", r.DailyFeeCents), ("status", r.Status), ("createdAt", r.CreatedAt), ("loanId", r.LoanId));

    /// <summary>LOAN-1: links the reservation to the loan that fulfilled it.</summary>
    public static async Task MarkCheckedOutAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string id, string loanId) =>
        await conn.ExecAsync("UPDATE reservations SET status = @status, loan_id = @loanId WHERE id = @id", tx,
            ("status", ReservationStatuses.CheckedOut), ("loanId", loanId), ("id", id));

    /// <summary>RES-8: expires every reservation still reserved after its start date; returns what it expired.</summary>
    public static async Task<List<(string Id, string MemberId, DateOnly Start, long Fee)>> ExpireDueAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, DateOnly today, CancellationToken ct)
    {
        var expired = new List<(string Id, string MemberId, DateOnly Start, long Fee)>();
        await using var reader = await conn.Sql("""
                UPDATE reservations SET status = @expired
                WHERE status = @reserved AND start_date < @today
                RETURNING id, member_id, start_date, daily_fee_cents
                """, tx, ("expired", ReservationStatuses.Expired), ("reserved", ReservationStatuses.Reserved), ("today", today))
            .ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            expired.Add((reader.GetString(0), reader.GetString(1), reader.GetFieldValue<DateOnly>(2), reader.GetInt64(3)));
        return expired;
    }

    /// <summary>RES-7.</summary>
    public static async Task CancelAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string id) =>
        await conn.ExecAsync("UPDATE reservations SET status = @status WHERE id = @id", tx,
            ("status", ReservationStatuses.Cancelled), ("id", id));

    public static ReservationResponse Read(NpgsqlDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("id")),
        reader.GetString(reader.GetOrdinal("tool_id")),
        reader.GetString(reader.GetOrdinal("member_id")),
        reader.GetFieldValue<DateOnly>(reader.GetOrdinal("start_date")),
        reader.GetFieldValue<DateOnly>(reader.GetOrdinal("end_date")),
        reader.GetInt64(reader.GetOrdinal("daily_fee_cents")),
        reader.GetString(reader.GetOrdinal("status")),
        reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("created_at")),
        reader.Get<string>("loan_id"));
}
