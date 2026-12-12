namespace Toolshed.Infrastructure.Clock;

/// <summary>The server clock (OPS-3). Every "today" and every timestamp comes from here.</summary>
public interface IClock
{
    /// <summary>The current UTC time, truncated to the whole second (GEN-4).</summary>
    DateTime UtcNow { get; }

    /// <summary>The current UTC calendar date.</summary>
    DateOnly Today { get; }
}
