using Npgsql;
using Toolshed.Infrastructure.Database;

namespace Toolshed.Tests.Unit;

public class RequestDbTests
{
    [Fact]
    public async Task An_after_commit_action_needs_a_transaction_to_follow()
    {
        await using var db = new RequestDb(NpgsqlDataSource.Create("Host=unused.invalid"));

        Assert.Throws<InvalidOperationException>(() => db.AfterCommit(() => { }));
    }
}

/// <summary>RequestDb against a real database: after-commit actions follow the commit, and only the commit.</summary>
public class RequestDbCommitTests(Toolshed.Tests.Infrastructure.ToolshedApp app) : IClassFixture<Toolshed.Tests.Infrastructure.ToolshedApp>
{
    private NpgsqlDataSource DataSource() =>
        NpgsqlDataSource.Create(Toolshed.Infrastructure.Database.DatabaseUrl.ToConnectionString(app.Database.Url));

    [Fact]
    public async Task After_commit_actions_run_after_the_commit()
    {
        await using var source = DataSource();
        await using var db = new RequestDb(source);
        var ran = false;
        await db.BeginAsync();
        db.AfterCommit(() => ran = true);

        Assert.False(ran);
        await db.CommitAsync();
        Assert.True(ran);
    }

    [Fact]
    public async Task A_rollback_discards_after_commit_actions()
    {
        await using var source = DataSource();
        await using var db = new RequestDb(source);
        var ran = false;
        await db.BeginAsync();
        db.AfterCommit(() => ran = true);

        await db.RollbackAsync();
        await db.BeginAsync(); // a later transaction's commit must not run the discarded action
        await db.CommitAsync();

        Assert.False(ran);
    }
}
