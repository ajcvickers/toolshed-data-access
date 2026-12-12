using Npgsql;
using Toolshed.Infrastructure.Errors;
using Toolshed.Infrastructure.Json;

namespace Toolshed.Tools;

/// <summary>
/// The rules for changing the catalog of tools: adding (TOOL-1, TOOL-6), patching (TOOL-4) and retiring (TOOL-5). The
/// caller has begun the request's transaction and, to patch or retire, locked the tool's row.
/// </summary>
public static class ToolCatalog
{
    /// <summary>TOOL-1: inserts <paramref name="tool"/>. A tag held by a tool that is not retired gives 409 <c>duplicate-asset-tag</c>.</summary>
    public static Task AddAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ToolRow tool) =>
        UniqueAssetTagAsync(() => ToolQueries.InsertAsync(connection, transaction, tool));

    /// <summary>
    /// TOOL-6: creates every item of an import or none. <paramref name="items"/> holds one entry per input item, validated
    /// on its own into <paramref name="errors"/> (<c>null</c> for an item that is not an object). An asset tag repeated in
    /// the batch, or held by a tool that is not retired, is a validation error on every item carrying it; only tags that
    /// match the pattern are considered. All errors are reported together. Returns the tools in input order.
    /// </summary>
    public static async Task<List<ToolRow>> ImportAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<ToolInputValues?> items,
        ValidationErrors errors, DateTime now)
    {
        var tagged = items
            .Select((values, i) => (Index: i, Tag: values?.AssetTag is { HasValue: true } tag ? tag.Value! : null))
            .Where(item => item.Tag is not null)
            .ToList();
        foreach (var repeated in tagged.GroupBy(item => item.Tag, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            foreach (var item in repeated) errors.Add($"tools[{item.Index}].assetTag", "is repeated in this import");
        }

        var taken = await ToolQueries.TakenAssetTagsAsync(
            connection, transaction, tagged.Select(item => item.Tag!).Distinct(StringComparer.Ordinal).ToList());
        foreach (var item in tagged.Where(item => taken.Contains(item.Tag!)))
        {
            errors.Add($"tools[{item.Index}].assetTag", "is used by another tool");
        }
        errors.ThrowIfAny();

        var tools = items.Select(values => ToolInput.NewTool(values!, now)).ToList();
        // Inserting in tag order makes concurrent imports take the unique index's locks in one global order, so two imports
        // sharing tags in different orders can't deadlock. A concurrent create may still take a tag after the check above.
        await UniqueAssetTagAsync(async () =>
        {
            foreach (var tool in tools.OrderBy(tool => tool.AssetTag, StringComparer.Ordinal))
            {
                await ToolQueries.InsertAsync(connection, transaction, tool);
            }
        });
        return tools;
    }

    /// <summary>
    /// TOOL-4: writes the patched <paramref name="tool"/>. A tag held by another tool that is not retired gives 409
    /// <c>duplicate-asset-tag</c>; only possible for a tool that is not retired itself.
    /// </summary>
    public static Task UpdateAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ToolRow tool) =>
        UniqueAssetTagAsync(() => ToolQueries.UpdateAsync(connection, transaction, tool));

    /// <summary>
    /// TOOL-5: retires <paramref name="tool"/>, unless it has a <c>reserved</c> reservation or an active loan (409
    /// <c>tool-in-use</c>). Retiring a retired tool changes nothing.
    /// </summary>
    public static async Task RetireAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ToolRow tool, DateOnly today)
    {
        if (await ToolQueries.IsInUseAsync(connection, transaction, tool.Id, today))
        {
            throw Problem.ToolInUse();
        }
        await ToolQueries.RetireAsync(connection, transaction, tool.Id);
    }

    /// <summary>
    /// TOOL-2: asset tags are unique among tools that are not retired. The unique index decides, so this holds for
    /// concurrent writes too (GEN-17).
    /// </summary>
    private static async Task UniqueAssetTagAsync(Func<Task> write)
    {
        try
        {
            await write();
        }
        catch (PostgresException e) when (e is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: ToolQueries.ActiveAssetTagIndex })
        {
            throw Problem.DuplicateAssetTag();
        }
    }
}
