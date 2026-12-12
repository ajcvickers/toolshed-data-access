using System.Security.Cryptography;
using Npgsql;
using Toolshed.Infrastructure.Database;
using Toolshed.Infrastructure.Paging;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Unit;

/// <summary>PAGE-1: sort keys too long for a 512-character cursor are kept server-side.</summary>
public class CursorAnchorTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private static readonly object Filters = new { sort = (string?)null };

    // 100 characters of four UTF-8 bytes each: the longest tool name (TOOL-2), lower-cased.
    private static readonly string[] LongKeys = [string.Concat(Enumerable.Repeat("𝒜", 100)), "0193a8f2c4d97c1e8b5a3f6e2d1c0b9a"];

    private async Task<CursorCodec> CodecAsync()
    {
        await app.Anonymous().GetAsync("/health"); // the server has migrated the database
        return new CursorCodec(NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(app.Database.Url)), RandomNumberGenerator.GetBytes(32));
    }

    [Fact]
    public async Task Oversized_sort_keys_still_give_a_short_cursor_that_round_trips()
    {
        var codec = await CodecAsync();

        var cursor = await codec.EncodeAsync("GET /tools", Filters, LongKeys);

        Assert.Matches("^[A-Za-z0-9_-]{16,512}$", cursor);
        Assert.Equal(LongKeys, await codec.DecodeAsync("GET /tools", Filters, cursor));
        Assert.Equal(cursor, await codec.EncodeAsync("GET /tools", Filters, LongKeys));
    }

    [Fact]
    public async Task An_anchored_cursor_is_still_tied_to_its_filters()
    {
        var codec = await CodecAsync();

        var cursor = await codec.EncodeAsync("GET /tools", Filters, LongKeys);

        await CursorCodecTests.AssertInvalidAsync(() => codec.DecodeAsync("GET /tools", new { sort = "-name" }, cursor));
    }

    [Fact]
    public async Task An_anchored_cursor_from_before_a_reset_is_invalid()
    {
        var codec = await CodecAsync();
        var cursor = await codec.EncodeAsync("GET /tools", Filters, LongKeys);

        await app.ResetAsync();

        await CursorCodecTests.AssertInvalidAsync(() => codec.DecodeAsync("GET /tools", Filters, cursor));
    }
}
