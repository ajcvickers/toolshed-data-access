namespace Toolshed.Api.Infrastructure;

/// <summary>The problem types of requirements §13.</summary>
public enum ProblemType
{
    Validation,
    InvalidCursor,
    Unauthenticated,
    Forbidden,
    MemberSuspended,
    NotFound,
    DuplicateEmail,
    DuplicateAssetTag,
    ProtectedMember,
    ToolInUse,
    ToolUnavailable,
    BalanceLimitExceeded,
    ActiveLimitExceeded,
    ReservationConflict,
    InvalidState,
    IdempotencyKeyInProgress,
    PreconditionFailed,
    IdempotencyKeyReuse,
    PreconditionRequired,
}

/// <summary>Builds RFC 9457 problem responses (GEN-6).</summary>
public static class Problems
{
    public const string TypePrefix = "https://toolshed.example/problems/";

    private static readonly Dictionary<ProblemType, (string Slug, int Status, string Title)> Catalog = new()
    {
        [ProblemType.Validation] = ("validation", 400, "The request is invalid."),
        [ProblemType.InvalidCursor] = ("invalid-cursor", 400, "The cursor is invalid."),
        [ProblemType.Unauthenticated] = ("unauthenticated", 401, "Authentication is required."),
        [ProblemType.Forbidden] = ("forbidden", 403, "You may not do this."),
        [ProblemType.MemberSuspended] = ("member-suspended", 403, "The member is suspended."),
        [ProblemType.NotFound] = ("not-found", 404, "Not found."),
        [ProblemType.DuplicateEmail] = ("duplicate-email", 409, "The email is already in use."),
        [ProblemType.DuplicateAssetTag] = ("duplicate-asset-tag", 409, "The asset tag is already in use."),
        [ProblemType.ProtectedMember] = ("protected-member", 409, "The built-in admin cannot be changed this way."),
        [ProblemType.ToolInUse] = ("tool-in-use", 409, "The tool is reserved or on loan."),
        [ProblemType.ToolUnavailable] = ("tool-unavailable", 409, "The tool is unavailable."),
        [ProblemType.BalanceLimitExceeded] = ("balance-limit-exceeded", 409, "The member's balance is over the limit."),
        [ProblemType.ActiveLimitExceeded] = ("active-limit-exceeded", 409, "The member has too many active items."),
        [ProblemType.ReservationConflict] = ("reservation-conflict", 409, "The tool is not free for that range."),
        [ProblemType.InvalidState] = ("invalid-state", 409, "The resource is not in a state that allows this."),
        [ProblemType.IdempotencyKeyInProgress] = ("idempotency-key-in-progress", 409, "A request with this key is in progress."),
        [ProblemType.PreconditionFailed] = ("precondition-failed", 412, "The If-Match precondition failed."),
        [ProblemType.IdempotencyKeyReuse] = ("idempotency-key-reuse", 422, "The idempotency key was used for a different request."),
        [ProblemType.PreconditionRequired] = ("precondition-required", 428, "If-Match is required."),
    };

    public static Reply Of(ProblemType type)
    {
        var (slug, status, title) = Catalog[type];
        return Reply.Problem(status, new ProblemBody(TypePrefix + slug, title, status));
    }

    public static Reply Validation(IReadOnlyDictionary<string, string[]> errors)
    {
        var (slug, status, title) = Catalog[ProblemType.Validation];
        return Reply.Problem(status, new ValidationProblemBody(TypePrefix + slug, title, status, errors));
    }

    public static Reply Validation(Errors errors) => Validation(errors.ToDictionary());

    /// <summary>GEN-7: a body that is not valid JSON or not an object; the error keys are unspecified.</summary>
    public static Reply InvalidBody() =>
        Validation(new Dictionary<string, string[]> { ["body"] = ["must be a JSON object."] });

    public static Reply NotFound() => Of(ProblemType.NotFound);
    public static Reply Forbidden() => Of(ProblemType.Forbidden);
    public static Reply MemberSuspended() => Of(ProblemType.MemberSuspended);

    /// <summary>Unhandled failures; deliberately not one of the §13 types.</summary>
    public static Reply Internal() =>
        Reply.Problem(500, new ProblemBody(TypePrefix + "internal", "An unexpected error occurred.", 500));

    public sealed record ProblemBody(string Type, string Title, int Status);

    public sealed record ValidationProblemBody(
        string Type, string Title, int Status, IReadOnlyDictionary<string, string[]> Errors);
}
