using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

public static class ToolEndpoints
{
    public static void MapTools(this IEndpointRouteBuilder app)
    {
        app.MapPost("/tools", CreateTool.Handle).Access(Allowed.Staff);
        app.MapPost("/tools/import", ImportTools.Handle).Access(Allowed.Staff);
        app.MapGet("/tools", SearchTools.Handle).Access(SearchTools.MaySearch);
        app.MapGet("/tools/{id}/availability", ToolAvailability.Handle).Access(Visible.Tool, Allowed.Anyone);
        app.MapGet("/tools/{id}", GetTool.Handle).Access(Visible.Tool, Allowed.Anyone);
        app.MapPatch("/tools/{id}", PatchTool.Handle).Access(Visible.Tool, Allowed.Staff);
        app.MapDelete("/tools/{id}", RetireTool.Handle).Access(Visible.Tool, Allowed.Staff);
    }
}
