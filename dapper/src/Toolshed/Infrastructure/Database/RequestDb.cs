using System.Data;
using Npgsql;

namespace Toolshed.Infrastructure.Database;

/// <summary>
/// The request's unit of work: one connection, opened on first use, and at most one transaction. Authentication, the
/// expiry sweep, idempotency and the handler all share it. Handlers begin the transaction but never commit it:
/// <see cref="Http.RequestTransactionFilter"/> commits after the handler succeeds (and, for idempotent endpoints, after
/// storing the response in the same transaction). Disposal at the end of the request rolls back anything uncommitted and
/// returns the connection to the pool.
/// </summary>
public sealed class RequestDb(NpgsqlDataSource dataSource) : IAsyncDisposable
{
    private NpgsqlConnection? _connection;
    private readonly List<Action> _afterCommit = [];

    /// <summary>The open transaction, if the handler began one.</summary>
    public NpgsqlTransaction? Transaction { get; private set; }

    /// <summary>The request's connection, opened on first use.</summary>
    public async ValueTask<NpgsqlConnection> ConnectionAsync(CancellationToken cancellationToken = default) =>
        _connection ??= await dataSource.OpenConnectionAsync(cancellationToken);

    /// <summary>Begins the request's transaction. A request has at most one.</summary>
    public async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> BeginAsync(
        CancellationToken cancellationToken = default, IsolationLevel isolation = IsolationLevel.ReadCommitted)
    {
        if (Transaction is not null)
        {
            throw new InvalidOperationException("The request already has a transaction.");
        }
        var connection = await ConnectionAsync(cancellationToken);
        Transaction = await connection.BeginTransactionAsync(isolation, cancellationToken);
        return (connection, Transaction);
    }

    /// <summary>
    /// Runs <paramref name="action"/> once the request's transaction has committed (never, if it doesn't). Needs an open
    /// transaction: an action registered outside one would describe work that is not in it.
    /// </summary>
    public void AfterCommit(Action action)
    {
        if (Transaction is null)
        {
            throw new InvalidOperationException("AfterCommit needs the request's transaction; call BeginAsync first.");
        }
        _afterCommit.Add(action);
    }

    /// <summary>Commits the transaction, if there is one, then runs its <see cref="AfterCommit"/> actions.</summary>
    public async Task CommitAsync()
    {
        if (Transaction is not { } transaction)
        {
            return;
        }
        Transaction = null;
        await transaction.CommitAsync(CancellationToken.None);
        await transaction.DisposeAsync();
        foreach (var action in _afterCommit)
        {
            action();
        }
        _afterCommit.Clear();
    }

    /// <summary>Rolls back the transaction, if there is one.</summary>
    public async Task RollbackAsync()
    {
        _afterCommit.Clear();
        if (Transaction is { } transaction)
        {
            Transaction = null;
            await transaction.RollbackAsync(CancellationToken.None);
            await transaction.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is null)
        {
            return;
        }
        try
        {
            if (_connection.State == ConnectionState.Open)
            {
                await RollbackAsync();
            }
        }
        finally
        {
            await _connection.DisposeAsync(); // even if the rollback failed, so the connection goes back to the pool
        }
    }
}
