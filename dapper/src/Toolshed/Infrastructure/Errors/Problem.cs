namespace Toolshed.Infrastructure.Errors;

/// <summary>Factories for every problem type in requirements §13.</summary>
public static class Problem
{
    public const string TypeBase = "https://toolshed.example/problems/";

    public static ApiException Validation(IReadOnlyDictionary<string, string[]> errors) =>
        new(400, "validation", "The request is not valid.", errors);

    public static ApiException InvalidCursor() => new(400, "invalid-cursor", "The cursor is not valid for this request.");

    public static ApiException Unauthenticated() => new(401, "unauthenticated", "A valid API key is required.");

    public static ApiException Forbidden() => new(403, "forbidden", "You are not allowed to do this.");

    public static ApiException MemberSuspended() => new(403, "member-suspended", "The member is suspended.");

    public static ApiException NotFound() => new(404, "not-found", "The resource was not found.");

    public static ApiException DuplicateEmail() => new(409, "duplicate-email", "The email is already in use.");

    public static ApiException DuplicateAssetTag() =>
        new(409, "duplicate-asset-tag", "The asset tag is already in use by another tool.");

    public static ApiException ProtectedMember() =>
        new(409, "protected-member", "The built-in admin's role and status cannot be changed.");

    public static ApiException ToolInUse() => new(409, "tool-in-use", "The tool has a reservation or an active loan.");

    public static ApiException ToolUnavailable() => new(409, "tool-unavailable", "The tool is not available.");

    public static ApiException BalanceLimitExceeded() =>
        new(409, "balance-limit-exceeded", "The member's balance is over the limit.");

    public static ApiException ActiveLimitExceeded() =>
        new(409, "active-limit-exceeded", "The member already has the maximum number of active items.");

    public static ApiException ReservationConflict() =>
        new(409, "reservation-conflict", "The tool is not free for the requested dates.");

    public static ApiException InvalidState() => new(409, "invalid-state", "The resource is not in a state that allows this.");

    public static ApiException IdempotencyKeyInProgress() =>
        new(409, "idempotency-key-in-progress", "A request with this idempotency key is still being processed.");

    public static ApiException PreconditionFailed() => new(412, "precondition-failed", "The If-Match header does not match.");

    public static ApiException IdempotencyKeyReuse() =>
        new(422, "idempotency-key-reuse", "The idempotency key was used for a different request.");

    public static ApiException PreconditionRequired() =>
        new(428, "precondition-required", "An If-Match header is required.");
}
