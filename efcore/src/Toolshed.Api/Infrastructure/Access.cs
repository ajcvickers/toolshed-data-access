using Toolshed.Api.Data;
using Toolshed.Api.Domain;

namespace Toolshed.Api.Infrastructure;

/// <summary>Finds the resource named by the path's {id} if the caller may see it (AUTH-5), or null.</summary>
public delegate Task<object?> ResourceLookup(ToolshedDb db, string id, Caller caller);

/// <summary>Whether the caller may use the endpoint (AUTH-6 and the per-property role limits of GEN-8 step 4).</summary>
public delegate ValueTask<bool> Permission(AccessContext access);

/// <summary>What a permission can look at: the caller, the request and the resource found for the path.</summary>
public sealed class AccessContext(Caller caller, HttpContext http, object? resource)
{
    public Caller Caller { get; } = caller;
    public HttpContext Http { get; } = http;

    public T Resource<T>() where T : class =>
        resource as T ?? throw new InvalidOperationException($"The endpoint declares no {typeof(T).Name} resource.");

    /// <summary>The request body (read once per request); some 403s depend on it (RES-1, MEM-7).</summary>
    public Task<JsonBody> BodyAsync() => JsonBody.ReadAsync(Http);
}

/// <summary>The access rules of one endpoint: GEN-8 steps 3 (resource) and 4 (permission).</summary>
public sealed record AccessPolicy(ResourceLookup? Resource, Permission Permission);

/// <summary>Marks an endpoint that supports Idempotency-Key (IDEM-1).</summary>
public sealed class IdempotentEndpoint
{
    public static readonly IdempotentEndpoint Instance = new();
}

/// <summary>Permissions by role (AUTH-3: each role can do everything the role before it can).</summary>
public static class Allowed
{
    public static readonly Permission Anyone = _ => ValueTask.FromResult(true);
    public static readonly Permission Staff = access => ValueTask.FromResult(access.Caller.IsStaff);
    public static readonly Permission Admin = access => ValueTask.FromResult(access.Caller.IsAdmin);

    /// <summary>An admin, or the member the path names.</summary>
    public static readonly Permission AdminOrSelf = access =>
        ValueTask.FromResult(access.Caller.IsAdmin || access.Resource<Member>().Id == access.Caller.Id);
}

public static class AccessEndpoints
{
    /// <summary>Who may call the endpoint. Every endpoint behind the request pipeline must declare this.</summary>
    public static RouteHandlerBuilder Access(this RouteHandlerBuilder endpoint, Permission permission) =>
        endpoint.WithMetadata(new AccessPolicy(null, permission));

    /// <summary>The resource the path's {id} names (404 when the caller can't see it), then who may call the endpoint.</summary>
    public static RouteHandlerBuilder Access(this RouteHandlerBuilder endpoint, ResourceLookup resource, Permission permission) =>
        endpoint.WithMetadata(new AccessPolicy(resource, permission));

    /// <summary>Declares that the endpoint supports Idempotency-Key (IDEM-1).</summary>
    public static RouteHandlerBuilder WithIdempotency(this RouteHandlerBuilder endpoint) =>
        endpoint.WithMetadata(IdempotentEndpoint.Instance);
}

/// <summary>
/// Runs the GEN-8 steps that every endpoint shares, in order, before its handler: (1, authentication, is the
/// middleware) 2 idempotency replay or conflict, 3 the path's resource (404), 4 permission (403 forbidden), 5 a
/// suspended caller on a state-changing request (403 member-suspended, AUTH-4). Handlers start at step 6.
/// </summary>
public static class RequestPipeline
{
    public static RouteGroupBuilder UseRequestPipeline(this RouteGroupBuilder group)
    {
        group.WithMetadata(PipelineEndpoint.Instance);
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var metadata = invocation.HttpContext.GetEndpoint()!.Metadata;
            var policy = metadata.GetMetadata<AccessPolicy>()
                         ?? throw new InvalidOperationException("The endpoint declares no access policy.");
            EndpointFilterDelegate checkAccess = inner => CheckAccessAsync(policy, inner, next);
            return metadata.GetMetadata<IdempotentEndpoint>() is null
                ? await checkAccess(invocation)
                : await invocation.HttpContext.RequestServices.GetRequiredService<IdempotencyFilter>()
                    .InvokeAsync(invocation, checkAccess);
        });
        return group;
    }

    /// <summary>Fails at startup if an endpoint behind the pipeline declares no access policy.</summary>
    public static void VerifyAccessPolicies(this IEndpointRouteBuilder app)
    {
        var missing = app.DataSources.SelectMany(source => source.Endpoints)
            .Where(e => e.Metadata.GetMetadata<PipelineEndpoint>() is not null && e.Metadata.GetMetadata<AccessPolicy>() is null)
            .Select(e => e.DisplayName)
            .ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException("Endpoints without an access policy: " + string.Join(", ", missing));
    }

    private sealed class PipelineEndpoint
    {
        public static readonly PipelineEndpoint Instance = new();
    }

    private static async ValueTask<object?> CheckAccessAsync(AccessPolicy policy, EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        var ctx = http.RequestServices.GetRequiredService<RequestContext>();
        if (policy.Resource is { } lookup)
        {
            var id = http.Request.RouteValues["id"] as string
                     ?? throw new InvalidOperationException("A resource endpoint needs an {id} route parameter.");
            ctx.PathResource = await lookup(http.RequestServices.GetRequiredService<ToolshedDb>(), id, ctx.Caller);
            if (ctx.PathResource is null) return Deny(ctx, Problems.NotFound());
        }
        if (!await policy.Permission(new AccessContext(ctx.Caller, http, ctx.PathResource))) return Deny(ctx, Problems.Forbidden());
        if (ctx.Caller.IsSuspended && !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
            return Deny(ctx, Problems.MemberSuspended());
        return await next(invocation);
    }

    private static Reply Deny(RequestContext ctx, Reply problem)
    {
        ctx.AccessDenied = true;
        return problem;
    }
}
