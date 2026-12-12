using Dapper;
using Npgsql;
using Toolshed.Infrastructure.Database;
using Toolshed.Members;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tools;

namespace Toolshed.Tests.Unit;

/// <summary>
/// The row locks that serialize bookings and PATCHes must not block inserts whose foreign keys reference the locked row
/// (ledger entries for a member, reservations and loans for a tool). Otherwise the expiry sweep stalls behind a booking,
/// and a checkout posting a fee for a member can deadlock against a booking for that member.
/// </summary>
public class RowLockTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(DatabaseUrl.ToConnectionString(app.Database.Url));
        await connection.OpenAsync();
        await connection.ExecuteAsync("set lock_timeout = '2s'");
        return connection;
    }

    [Fact]
    public async Task A_locked_member_still_accepts_ledger_entries()
    {
        var member = await app.CreateMemberAsync();
        await using var holder = await OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        Assert.NotNull(await MemberQueries.FindForUpdateAsync(holder, member.Id, transaction));

        await using var other = await OpenAsync();
        await other.ExecuteAsync("""
            insert into ledger_entries (id, member_id, type, amount_cents, posted_at)
            values ('lock-test-entry', @id, 'payment', -1, now())
            """, new { id = member.Id });
    }

    [Fact]
    public async Task A_locked_tool_still_accepts_reservations()
    {
        var member = await app.CreateMemberAsync();
        var tool = await app.CreateToolAsync();
        await using var holder = await OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        Assert.NotNull(await ToolQueries.FindForUpdateAsync(holder, tool.Id, transaction));

        await using var other = await OpenAsync();
        await other.ExecuteAsync("""
            insert into reservations (id, tool_id, member_id, start_date, end_date, daily_fee_cents, status, created_at)
            values ('lock-test-reservation', @toolId, @memberId, '2030-01-01', '2030-01-02', 0, 'cancelled', now())
            """, new { toolId = tool.Id, memberId = member.Id });
    }
}
