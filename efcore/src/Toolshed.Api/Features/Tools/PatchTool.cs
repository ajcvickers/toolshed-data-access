using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-4: PATCH /tools/{id} (staff), JSON merge patch with If-Match.</summary>
public static class PatchTool
{
    public static async Task<Reply> Handle(string id, HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var body = await JsonBody.ReadAsync(http);

        await using var transaction = await db.BeginWorkAsync();
        var tool = (await db.LockToolAsync(id))!;
        if (Preconditions.CheckIfMatch(http.Request, ETags.For(tool.Id, tool.Version)) is { } failed) return failed;
        if (!body.IsObject) return Problems.InvalidBody();

        var errors = new Errors();
        var fields = ToolRules.Read(body, errors, prefix: "", isPatch: true);
        if (errors.Any) return Problems.Validation(errors);

        ToolRules.Apply(tool, fields);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException e) when (DbErrors.IsUniqueViolation(e, CreateTool.ActiveAssetTagIndex))
        {
            return Problems.Of(ProblemType.DuplicateAssetTag);
        }
        await transaction.CommitAsync();
        return Reply.Ok(ToolDto.From(tool), ETags.For(tool.Id, tool.Version));
    }
}
