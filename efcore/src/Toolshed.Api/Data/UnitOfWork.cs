using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Toolshed.Api.Data;

/// <summary>
/// Handlers start their transaction here, never with Database.BeginTransactionAsync. When the request already runs
/// in a transaction (the idempotency filter opens one, so that the stored response commits together with the work),
/// the handler joins it: its commit then only marks the end of its work, and the owner of the transaction commits.
/// </summary>
public static class UnitOfWork
{
    public static async Task<IDbContextTransaction> BeginWorkAsync(this ToolshedDb db) =>
        db.Database.CurrentTransaction is { } ambient
            ? new JoinedTransaction(ambient)
            : await db.Database.BeginTransactionAsync();

    /// <summary>A handler's view of a transaction it did not start: committing and disposing are left to its owner.</summary>
    private sealed class JoinedTransaction(IDbContextTransaction owner) : IDbContextTransaction
    {
        public Guid TransactionId => owner.TransactionId;

        public void Commit() { }
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        // Rolling back would end the owner's transaction; the owner decides what to keep.
        public void Rollback() => throw new InvalidOperationException("A joined transaction is rolled back by its owner.");
        public Task RollbackAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException(
            "A joined transaction is rolled back by its owner.");

        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
