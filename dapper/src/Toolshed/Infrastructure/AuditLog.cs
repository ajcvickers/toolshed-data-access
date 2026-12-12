using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Database;

namespace Toolshed.Infrastructure;

/// <summary>
/// Log lines (category <c>Toolshed.Audit</c>) for changes to who can do what, and to money: members created or changed,
/// API keys rotated, payments and waivers. A line is written only once the request's transaction commits, and never
/// carries an API key.
/// </summary>
public sealed class AuditLog(ILoggerFactory loggers)
{
    private readonly ILogger _logger = loggers.CreateLogger("Toolshed.Audit");

    /// <summary>Records that the caller did <paramref name="action"/> to member <paramref name="memberId"/>, after commit.</summary>
    public void Record(HttpContext http, RequestDb db, string action, string memberId, string details = "")
    {
        var callerId = http.GetCaller().MemberId;
        db.AfterCommit(() => _logger.LogInformation(
            "{Action} for member {MemberId} by {CallerId}{Details}", action, memberId, callerId, details.Length > 0 ? ": " + details : ""));
    }
}
