using Npgsql;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Tools;

/// <summary>A tool row as the handlers need it.</summary>
public sealed record ToolRow(string Id, ToolInput Fields, bool Retired, DateTimeOffset CreatedAt, int Version)
{
    public string ETag => ETags.Format(Id, Version);

    public ToolResponse ToResponse() => new(
        Id, Fields.AssetTag, Fields.Name, Fields.Description, Fields.Category, Fields.Tags, Fields.Condition,
        Fields.DailyFeeCents, Fields.DepositCents, Retired, CreatedAt);
}

public static class ToolQueries
{
    public const string Columns = """
        t.id, t.asset_tag, t.name, t.description, t.category, t.tags, t.condition, t.daily_fee_cents,
        t.deposit_cents, t.retired, t.created_at, t.version
        """;

    public const string From = "tools t";

    public const string AssetTagUniqueIndex = "tools_asset_tag_unique";

    public static async Task<ToolRow?> GetAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string id, bool forUpdate = false)
    {
        await using var reader = await conn.Sql($"SELECT {Columns} FROM {From} WHERE t.id = @id" + (forUpdate ? " FOR NO KEY UPDATE" : ""), tx, ("id", id))
            .ExecuteReaderAsync();
        return await reader.ReadAsync() ? Read(reader) : null;
    }

    public static ToolRow Read(NpgsqlDataReader reader) => new(
        reader.GetString(reader.GetOrdinal("id")),
        new ToolInput(
            reader.GetString(reader.GetOrdinal("asset_tag")),
            reader.GetString(reader.GetOrdinal("name")),
            reader.Get<string>("description"),
            reader.GetString(reader.GetOrdinal("category")),
            reader.GetFieldValue<string[]>(reader.GetOrdinal("tags")),
            reader.GetString(reader.GetOrdinal("condition")),
            reader.GetInt64(reader.GetOrdinal("daily_fee_cents")),
            reader.GetInt64(reader.GetOrdinal("deposit_cents"))),
        reader.GetBoolean(reader.GetOrdinal("retired")),
        reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("created_at")),
        reader.GetInt32(reader.GetOrdinal("version")));

    /// <summary>Whether any resource property differs (ETAG-1); tags compare by content.</summary>
    public static bool Differs(ToolInput a, ToolInput b) =>
        a with { Tags = [] } != b with { Tags = [] } || !a.Tags.SequenceEqual(b.Tags, StringComparer.Ordinal);

    /// <summary>Inserts a new tool. A duplicate asset tag surfaces as a unique violation on <see cref="AssetTagUniqueIndex"/>.</summary>
    public static async Task<ToolRow> InsertAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, ToolInput tool, DateTimeOffset now)
    {
        var row = new ToolRow(Ids.NewId(), tool, Retired: false, now, Version: 1);
        await conn.ExecAsync("""
            INSERT INTO tools (id, asset_tag, name, description, category, tags, condition, daily_fee_cents,
                               deposit_cents, retired, version, created_at)
            VALUES (@id, @assetTag, @name, @description, @category, @tags, @condition, @dailyFee, @deposit,
                    false, 1, @createdAt)
            """, tx, ("id", row.Id), ("assetTag", tool.AssetTag), ("name", tool.Name), ("description", tool.Description),
            ("category", tool.Category), ("tags", tool.Tags), ("condition", tool.Condition),
            ("dailyFee", tool.DailyFeeCents), ("deposit", tool.DepositCents), ("createdAt", now));
        return row;
    }

    /// <summary>Writes every field of <paramref name="tool"/> and its version. A duplicate asset tag fails as in <see cref="InsertAsync"/>.</summary>
    public static async Task UpdateAsync(NpgsqlConnection conn, NpgsqlTransaction tx, ToolRow tool)
    {
        var f = tool.Fields;
        await conn.ExecAsync("""
            UPDATE tools SET asset_tag = @assetTag, name = @name, description = @description, category = @category,
                             tags = @tags, condition = @condition, daily_fee_cents = @dailyFee,
                             deposit_cents = @deposit, version = @version
            WHERE id = @id
            """, tx, ("assetTag", f.AssetTag), ("name", f.Name), ("description", f.Description),
            ("category", f.Category), ("tags", f.Tags), ("condition", f.Condition), ("dailyFee", f.DailyFeeCents),
            ("deposit", f.DepositCents), ("version", tool.Version), ("id", tool.Id));
    }

    /// <summary>TOOL-5: marks the tool retired and bumps its version.</summary>
    public static async Task RetireAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string id) =>
        await conn.ExecAsync("UPDATE tools SET retired = true, version = version + 1 WHERE id = @id", tx, ("id", id));

    /// <summary>LOAN-4: sets the condition a tool came back in and bumps its version.</summary>
    public static async Task SetConditionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string id, string condition) =>
        await conn.ExecAsync("UPDATE tools SET condition = @condition, version = version + 1 WHERE id = @id", tx,
            ("condition", condition), ("id", id));
}
