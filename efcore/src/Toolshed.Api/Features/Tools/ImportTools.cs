using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-6: POST /tools/import (staff), all-or-nothing.</summary>
public static class ImportTools
{
    public const int MaxItems = 500;

    public sealed record ImportResult(IReadOnlyList<ToolDto> Items);

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var body = await JsonBody.ReadAsync(http);
        if (!body.IsObject) return Problems.InvalidBody();

        var errors = new Errors();
        var items = body.Array("tools", errors);
        if (!items.Ok || items.Value.Length is < 1 or > MaxItems)
        {
            // `tools` is then the only key reported.
            var only = new Errors();
            only.Add("tools", "must be an array of 1 to 500 tools.");
            return Problems.Validation(only);
        }

        var fields = new ToolFields?[items.Value.Length];
        for (var i = 0; i < items.Value.Length; i++)
        {
            if (items.Value[i].ValueKind != JsonValueKind.Object)
            {
                errors.Add($"tools[{i}]", "must be an object.");
                continue;
            }
            fields[i] = ToolRules.Read(JsonBody.FromElement(items.Value[i]), errors, $"tools[{i}].", isPatch: false);
        }
        await AddAssetTagConflicts(fields, errors, db);
        if (errors.Any) return Problems.Validation(errors);

        var tools = fields.Select(f => ToolRules.Create(f!, ctx.Now)).ToList();
        db.Tools.AddRange(tools);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException e) when (DbErrors.IsUniqueViolation(e, CreateTool.ActiveAssetTagIndex))
        {
            // Raced with a concurrent create of the same tag; which error the import gives is untested.
            return Problems.Of(ProblemType.DuplicateAssetTag);
        }
        return Reply.Created(new ImportResult(tools.Select(ToolDto.From).ToList()));
    }

    /// <summary>
    /// Keys every item whose (pattern-valid) asset tag repeats within the batch, including the first
    /// occurrence, or belongs to an existing non-retired tool.
    /// </summary>
    private static async Task AddAssetTagConflicts(ToolFields?[] fields, Errors errors, ToolshedDb db)
    {
        var tagged = fields
            .Select((f, i) => (Index: i, Tag: f is { AssetTag.Ok: true } ? f.AssetTag.Value : null))
            .Where(x => x.Tag is not null)
            .ToList();
        var tags = tagged.Select(x => x.Tag!).Distinct().ToList();
        var existing = (await db.Tools.AsNoTracking()
                .Where(t => !t.Retired && tags.Contains(t.AssetTag))
                .Select(t => t.AssetTag)
                .ToListAsync())
            .ToHashSet(StringComparer.Ordinal);

        foreach (var group in tagged.GroupBy(x => x.Tag!, StringComparer.Ordinal))
        {
            var duplicate = group.Count() > 1;
            if (!duplicate && !existing.Contains(group.Key)) continue;
            foreach (var (index, _) in group)
            {
                errors.Add($"tools[{index}].assetTag",
                    duplicate ? "duplicates another asset tag in this import." : "is already used by another tool.");
            }
        }
    }
}
