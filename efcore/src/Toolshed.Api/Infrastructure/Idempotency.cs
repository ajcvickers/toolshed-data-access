namespace Toolshed.Api.Infrastructure;

/// <summary>Constants for the Idempotency-Key header (IDEM-1).</summary>
public static class Idempotency
{
    public const string HeaderName = "Idempotency-Key";
    public const string InvalidKeyMessage = "must be 1 to 100 characters, each in 0x21–0x7E.";
}
