namespace Toolshed.Api.Infrastructure;

/// <summary>Problem type slugs and statuses (requirements §13).</summary>
public static class ProblemTypes
{
    public const string Validation = "validation";
    public const string InvalidCursor = "invalid-cursor";
    public const string Unauthenticated = "unauthenticated";
    public const string Forbidden = "forbidden";
    public const string MemberSuspended = "member-suspended";
    public const string NotFound = "not-found";
    public const string DuplicateEmail = "duplicate-email";
    public const string DuplicateAssetTag = "duplicate-asset-tag";
    public const string ProtectedMember = "protected-member";
    public const string ToolInUse = "tool-in-use";
    public const string ToolUnavailable = "tool-unavailable";
    public const string BalanceLimitExceeded = "balance-limit-exceeded";
    public const string ActiveLimitExceeded = "active-limit-exceeded";
    public const string ReservationConflict = "reservation-conflict";
    public const string InvalidState = "invalid-state";
    public const string IdempotencyKeyInProgress = "idempotency-key-in-progress";
    public const string PreconditionFailed = "precondition-failed";
    public const string IdempotencyKeyReuse = "idempotency-key-reuse";
    public const string PreconditionRequired = "precondition-required";

    // Not in §13: a body over the server's size limit, rejected before any endpoint reads it.
    public const string PayloadTooLarge = "payload-too-large";

    public static string Uri(string slug) => "https://toolshed.example/problems/" + slug;

    /// <summary>A human-readable title derived from the slug ("duplicate-email" becomes "Duplicate email").</summary>
    public static string Title(string slug) => char.ToUpperInvariant(slug[0]) + slug[1..].Replace('-', ' ');
}
