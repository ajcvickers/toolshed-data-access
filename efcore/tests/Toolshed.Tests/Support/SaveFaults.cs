using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Toolshed.Tests.Support;

/// <summary>
/// Simulates a server failure right after a save has written to the database: when armed for an entity type,
/// the next SaveChanges that inserts one throws after the rows are written. Registered in the test server only.
/// </summary>
public sealed class SaveFaults : SaveChangesInterceptor
{
    public static readonly SaveFaults Instance = new();

    private readonly ConditionalWeakTable<DbContext, object> _targeted = [];
    private Type? _armedFor;

    public void ArmOnce<TEntity>() => Volatile.Write(ref _armedFor, typeof(TEntity));

    public void Disarm() => Volatile.Write(ref _armedFor, null);

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var armed = Volatile.Read(ref _armedFor);
        if (armed is not null && eventData.Context is { } context
            && context.ChangeTracker.Entries().Any(e => e.State == EntityState.Added && e.Entity.GetType() == armed)
            && Interlocked.CompareExchange(ref _armedFor, null, armed) == armed)
        {
            _targeted.AddOrUpdate(context, armed);
        }
        return ValueTask.FromResult(result);
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context && _targeted.Remove(context))
            throw new InvalidOperationException("Injected failure after a save.");
        return ValueTask.FromResult(result);
    }
}
