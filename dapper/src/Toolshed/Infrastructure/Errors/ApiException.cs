namespace Toolshed.Infrastructure.Errors;

/// <summary>
/// A request outcome that is reported as RFC 9457 problem details (GEN-6). Thrown by handlers, rendered by
/// <see cref="ProblemMiddleware"/>. Create instances through <see cref="Problem"/>.
/// </summary>
public sealed class ApiException(
    int status,
    string typeName,
    string title,
    IReadOnlyDictionary<string, string[]>? errors = null) : Exception(title)
{
    public int Status { get; } = status;

    /// <summary>The last segment of the problem type URI, e.g. <c>not-found</c>.</summary>
    public string TypeName { get; } = typeName;

    public string Title { get; } = title;

    /// <summary>GEN-7 validation errors; present only for <c>validation</c> problems.</summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; } = errors;
}
