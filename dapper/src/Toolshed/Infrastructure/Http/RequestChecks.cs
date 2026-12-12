using Toolshed.Infrastructure.Auth;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Infrastructure.Http;

/// <summary>
/// GEN-8 steps 3–6 in one place, so no endpoint can apply them out of order: the path resource doesn't exist or isn't
/// visible (404), role and permission rules (403 <c>forbidden</c>), a suspended caller changing state (403
/// <c>member-suspended</c>, AUTH-4: every POST, PATCH and DELETE), then <c>If-Match</c> (428, 412). Steps 1–2
/// (authentication, idempotency) run before the endpoint; validation and business rules come after these checks.
/// </summary>
public static class RequestChecks
{
    /// <summary>Steps 3–6 for an endpoint with a path resource. Returns the resource.</summary>
    /// <param name="http">The request.</param>
    /// <param name="load">Finds the resource (locking it, if the endpoint changes it); <c>null</c> when it doesn't exist.</param>
    /// <param name="owner">The member the resource belongs to, for AUTH-5; omitted when every role may see it.</param>
    /// <param name="minimumRole">The lowest role allowed (AUTH-6).</param>
    /// <param name="forbidden">Any further rule giving 403 <c>forbidden</c>, such as MEM-7's limits.</param>
    /// <param name="etag">The resource's current ETag, when the endpoint needs <c>If-Match</c> (ETAG-2).</param>
    public static async Task<T> ResourceAsync<T>(
        HttpContext http,
        Func<Task<T?>> load,
        Func<T, string>? owner = null,
        Role minimumRole = Role.Member,
        Func<T, bool>? forbidden = null,
        Func<T, string>? etag = null) where T : class
    {
        var resource = await load() ?? throw Problem.NotFound();
        if (owner is not null)
        {
            http.GetCaller().RequireVisible(owner(resource));
        }
        Authorize(http, minimumRole, forbidden?.Invoke(resource) ?? false);
        if (etag is not null)
        {
            ETags.RequireIfMatch(http.Request, etag(resource));
        }
        return resource;
    }

    /// <summary>Steps 4–5 for an endpoint without a path resource (or after its own step 3).</summary>
    public static void Authorize(HttpContext http, Role minimumRole = Role.Member, bool forbidden = false)
    {
        var caller = http.GetCaller();
        caller.RequireRole(minimumRole);
        if (forbidden)
        {
            throw Problem.Forbidden();
        }
        if (ChangesState(http.Request))
        {
            caller.EnsureNotSuspended();
        }
    }

    /// <summary>AUTH-4: the state-changing methods.</summary>
    public static bool ChangesState(HttpRequest request) =>
        HttpMethods.IsPost(request.Method) || HttpMethods.IsPatch(request.Method) || HttpMethods.IsDelete(request.Method);
}
