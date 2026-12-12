using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-1: POST /tools (staff).</summary>
public static class CreateTool
{
    public const string ActiveAssetTagIndex = "ux_tools_asset_tag_active";

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var body = await JsonBody.ReadAsync(http);
        if (!body.IsObject) return Problems.InvalidBody();

        var errors = new Errors();
        var fields = ToolRules.Read(body, errors, prefix: "", isPatch: false);
        if (errors.Any) return Problems.Validation(errors);

        var tool = ToolRules.Create(fields, ctx.Now);
        db.Tools.Add(tool);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException e) when (DbErrors.IsUniqueViolation(e, ActiveAssetTagIndex))
        {
            return Problems.Of(ProblemType.DuplicateAssetTag);
        }
        return Reply.Created(ToolDto.From(tool), location: $"/tools/{tool.Id}", etag: ETags.For(tool.Id, tool.Version));
    }
}
