using System.Security.Cryptography;
using Npgsql;
using Toolshed.Infrastructure.Errors;
using Toolshed.Infrastructure.Paging;

namespace Toolshed.Tests.Unit;

public class CursorCodecTests
{
    // Inline cursors never touch the database, so the data source is never opened.
    private static readonly NpgsqlDataSource NoDatabase = NpgsqlDataSource.Create("Host=unused.invalid");
    private static readonly CursorCodec Codec = new(NoDatabase, RandomNumberGenerator.GetBytes(32));
    private static readonly object Filters = new { role = new[] { "member" }, q = (string?)null };
    private static readonly string[] Keys = ["638712345678900000", "0193a8f2c4d97c1e8b5a3f6e2d1c0b9a"];

    [Fact]
    public async Task A_cursor_round_trips_its_sort_keys()
    {
        var cursor = await Codec.EncodeAsync("GET /members", Filters, Keys);

        Assert.Equal(Keys, await Codec.DecodeAsync("GET /members", new { role = new[] { "member" }, q = (string?)null }, cursor));
    }

    [Fact]
    public async Task A_cursor_uses_only_id_characters_within_the_length_limits()
    {
        var cursor = await Codec.EncodeAsync("GET /members", Filters, Keys);

        Assert.Matches("^[A-Za-z0-9_-]{16,512}$", cursor);
    }

    [Fact]
    public async Task A_long_filter_does_not_lengthen_the_cursor()
    {
        var filters = new { q = new string('x', 2000) };

        var cursor = await Codec.EncodeAsync("GET /members", filters, Keys);

        Assert.True(cursor.Length < 512, $"{cursor.Length} chars");
        Assert.Equal(Keys, await Codec.DecodeAsync("GET /members", filters, cursor));
    }

    [Fact]
    public async Task Another_endpoint_rejects_the_cursor()
    {
        var cursor = await Codec.EncodeAsync("GET /members", Filters, Keys);

        await AssertInvalidAsync(() => Codec.DecodeAsync("GET /tools", Filters, cursor));
    }

    [Fact]
    public async Task Other_filters_reject_the_cursor()
    {
        var cursor = await Codec.EncodeAsync("GET /members", Filters, Keys);

        await AssertInvalidAsync(() => Codec.DecodeAsync("GET /members", new { role = new[] { "staff" }, q = (string?)null }, cursor));
        await AssertInvalidAsync(() => Codec.DecodeAsync("GET /members", new { role = (string[]?)null, q = (string?)null }, cursor));
    }

    [Fact]
    public async Task Another_key_rejects_the_cursor()
    {
        var cursor = await Codec.EncodeAsync("GET /members", Filters, Keys);

        await AssertInvalidAsync(() =>
            new CursorCodec(NoDatabase, RandomNumberGenerator.GetBytes(32)).DecodeAsync("GET /members", Filters, cursor));
    }

    public static TheoryData<string> Tamperings => new() { "change", "add", "remove" };

    [Theory]
    [MemberData(nameof(Tamperings))]
    public async Task Tampering_with_any_middle_character_is_detected(string tampering)
    {
        var cursor = await Codec.EncodeAsync("GET /members", Filters, Keys);

        for (var i = 1; i < cursor.Length - 1; i++)
        {
            var tampered = tampering switch
            {
                "change" => cursor[..i] + (cursor[i] == 'A' ? 'B' : 'A') + cursor[(i + 1)..],
                "add" => cursor[..i] + 'A' + cursor[i..],
                _ => cursor[..i] + cursor[(i + 1)..],
            };
            await AssertInvalidAsync(() => Codec.DecodeAsync("GET /members", Filters, tampered));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Removing_a_character_is_detected_whatever_the_cursor_length(int extraKeyLength)
    {
        var cursor = await Codec.EncodeAsync("GET /members", Filters, [new string('k', 10 + extraKeyLength), "id"]);

        for (var i = 1; i < cursor.Length - 1; i++)
        {
            await AssertInvalidAsync(() => Codec.DecodeAsync("GET /members", Filters, cursor[..i] + cursor[(i + 1)..]));
        }
    }

    [Theory]
    [InlineData("!!!!!!!!!!!!!!!!")]
    [InlineData("aaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaa")]
    [InlineData("a.b~c_d-eaaaaaaaaaaaaaaa")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAA====")]
    public async Task Garbage_is_an_invalid_cursor(string cursor)
    {
        await AssertInvalidAsync(() => Codec.DecodeAsync("GET /members", Filters, cursor));
    }

    [Fact]
    public async Task An_overlong_cursor_is_invalid()
    {
        await AssertInvalidAsync(() => Codec.DecodeAsync("GET /members", Filters, new string('A', 513)));
    }

    internal static async Task AssertInvalidAsync(Func<Task> decode)
    {
        var problem = await Assert.ThrowsAsync<ApiException>(decode);
        Assert.Equal("invalid-cursor", problem.TypeName);
    }
}
