using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-3: GET /tools/{id} (any role); retired tools are still returned.</summary>
public static class GetTool
{
    public static Reply Handle(HttpContext http, RequestContext ctx)
    {
        var tool = ctx.Resource<Tool>();
        var etag = ETags.For(tool.Id, tool.Version);
        return Preconditions.IfNoneMatchHits(http.Request, etag) ? Reply.NotModified(etag) : Reply.Ok(ToolDto.From(tool), etag);
    }
}
