using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Toolshed.Api.Data;

/// <summary>An entity whose ETag is derived from its version (ETAG-1).</summary>
public interface IVersioned
{
    string Id { get; }
    int Version { get; set; }
}

/// <summary>A property whose changes do not change the resource's ETag (e.g. a member's API key, ETAG-1).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NotVersionedAttribute : Attribute;

/// <summary>
/// Bumps the version of every versioned entity that is saved with a changed property, so handlers never do it by
/// hand. Setting a property to its current value is not a change, so a PATCH that changes nothing keeps the ETag.
/// </summary>
public sealed class VersionBumper : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Bump(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Bump(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void Bump(DbContext? context)
    {
        if (context is null) return;
        context.ChangeTracker.DetectChanges();
        foreach (var entry in context.ChangeTracker.Entries<IVersioned>().Where(e => e.State == EntityState.Modified))
        {
            var changed = entry.Properties.Any(p =>
                p.IsModified && p.Metadata.Name != nameof(IVersioned.Version)
                && p.Metadata.PropertyInfo?.IsDefined(typeof(NotVersionedAttribute), inherit: false) != true);
            if (changed) entry.Entity.Version++;
        }
    }
}
