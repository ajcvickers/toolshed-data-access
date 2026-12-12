namespace Toolshed.Infrastructure.Idempotency;

/// <summary>Endpoint metadata: the endpoint supports <c>Idempotency-Key</c> (§7).</summary>
public sealed class Idempotent
{
    public static readonly Idempotent Instance = new();

    private Idempotent()
    {
    }
}
