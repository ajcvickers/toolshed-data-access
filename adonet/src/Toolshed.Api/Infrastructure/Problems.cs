namespace Toolshed.Api.Infrastructure;

/// <summary>Factories for the problems handlers throw.</summary>
public static class Problems
{
    public static ProblemException NotFound() => new(ProblemTypes.NotFound, 404);

    public static ProblemException Unauthenticated() => new(ProblemTypes.Unauthenticated, 401);

    public static ProblemException Forbidden() => new(ProblemTypes.Forbidden, 403);

    public static ProblemException MemberSuspended() => new(ProblemTypes.MemberSuspended, 403);

    public static ProblemException PreconditionRequired() => new(ProblemTypes.PreconditionRequired, 428);

    public static ProblemException PreconditionFailed() => new(ProblemTypes.PreconditionFailed, 412);

    public static ProblemException InvalidCursor() => new(ProblemTypes.InvalidCursor, 400);

    public static ProblemException Conflict(string slug) => new(slug, 409);

    public static ProblemException IdempotencyKeyReuse() => new(ProblemTypes.IdempotencyKeyReuse, 422);

    public static ProblemException Validation(ValidationErrors errors) =>
        new(ProblemTypes.Validation, 400, errors.ToDictionary());
}
