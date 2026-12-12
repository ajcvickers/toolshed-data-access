namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Thrown by handlers to end a request with an RFC 9457 problem (GEN-6). Turned into a response by
/// <see cref="ProblemMiddleware"/>.
/// </summary>
public sealed class ProblemException(string slug, int status, IReadOnlyDictionary<string, string[]>? errors = null)
    : Exception(slug)
{
    public string Slug { get; } = slug;

    public int Status { get; } = status;

    public IReadOnlyDictionary<string, string[]>? Errors { get; } = errors;
}
