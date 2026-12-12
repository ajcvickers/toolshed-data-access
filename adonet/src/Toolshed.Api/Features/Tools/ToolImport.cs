using System.Text.Json;
using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>TOOL-6: all-or-nothing import of 1–500 tools.</summary>
public static class ToolImport
{
    private const int MaxItems = 500;

    private sealed record ImportResponse(IReadOnlyList<ToolResponse> Items);

    public static async Task<IResult> HandleAsync(HttpContext http, NpgsqlDataSource db, AppClock clock)
    {
        var caller = http.Caller();
        Guard.Role(caller, Role.Staff);
        Guard.NotSuspended(caller);

        var errors = new ValidationErrors();
        var body = (await RequestBody.ReadAsync(http.Request)).Reader(errors);
        if (body.Raw("tools") is not { ValueKind: JsonValueKind.Array } array
            || array.GetArrayLength() is 0 or > MaxItems)
        {
            errors.Add("tools", $"Must be an array of 1 to {MaxItems} tools.");
            throw Problems.Validation(errors);
        }

        var items = array.EnumerateArray().ToList();
        var inputs = new ToolInput?[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].ValueKind != JsonValueKind.Object)
                errors.Add($"tools[{i}]", "Must be an object.");
            else
                inputs[i] = ToolValidation.ValidateNew(new BodyReader(items[i], errors, $"tools[{i}]."));
        }

        await using var conn = await db.OpenConnectionAsync();
        await CheckDuplicateAssetTagsAsync(conn, items, errors);
        errors.ThrowIfAny();

        await using var tx = await conn.BeginTransactionAsync();
        var created = new ToolResponse[items.Count];
        try
        {
            var now = clock.Now;
            // Insert in asset-tag order so that concurrent imports wait on each other's tags in the same order
            // instead of deadlocking; the response keeps input order.
            foreach (var i in Enumerable.Range(0, items.Count).OrderBy(i => inputs[i]!.AssetTag, StringComparer.Ordinal))
                created[i] = (await ToolQueries.InsertAsync(conn, tx, inputs[i]!, now)).ToResponse();
            await tx.CommitAsync();
        }
        catch (PostgresException ex) when (Db.IsUniqueViolation(ex, ToolQueries.AssetTagUniqueIndex) || Db.IsDeadlock(ex))
        {
            // Only reachable when a concurrent write takes a tag after the check above (TOOL-6: untested which error).
            throw Problems.Conflict(ProblemTypes.DuplicateAssetTag);
        }

        return ApiResult.Created(new ImportResponse(created));
    }

    /// <summary>
    /// Keys <c>tools[i].assetTag</c> for every item whose valid asset tag repeats within the batch (all occurrences)
    /// or belongs to an existing tool that is not retired.
    /// </summary>
    private static async Task CheckDuplicateAssetTagsAsync(NpgsqlConnection conn, List<JsonElement> items, ValidationErrors errors)
    {
        var tags = new Dictionary<int, string>();
        for (var i = 0; i < items.Count; i++)
            if (items[i].ValueKind == JsonValueKind.Object
                && items[i].TryGetProperty("assetTag", out var tag)
                && tag.ValueKind == JsonValueKind.String
                && ToolValidation.IsAssetTag(tag.GetString()!))
                tags[i] = tag.GetString()!.ToUpperInvariant();

        var repeated = tags.GroupBy(t => t.Value).Where(g => g.Count() > 1).SelectMany(g => g.Select(t => t.Key));

        var existing = new HashSet<string>();
        await using (var reader = await conn.Sql(
                         "SELECT asset_tag FROM tools WHERE NOT retired AND asset_tag = ANY(@tags)", null,
                         ("tags", tags.Values.Distinct().ToArray()))
                     .ExecuteReaderAsync())
            while (await reader.ReadAsync())
                existing.Add(reader.GetString(0));

        foreach (var i in repeated.Concat(tags.Where(t => existing.Contains(t.Value)).Select(t => t.Key)).Distinct())
        {
            var key = $"tools[{i}].assetTag";
            if (!errors.Has(key)) errors.Add(key, "Duplicates another asset tag.");
        }
    }
}
