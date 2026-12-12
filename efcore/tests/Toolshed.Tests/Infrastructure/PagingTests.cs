using System.Text.RegularExpressions;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Infrastructure;

public class PagingTests
{
    private readonly CursorCodec _codec = new();

    [Fact]
    public void Roundtrip()
    {
        var cursor = _codec.Encode("tools", "a=1", ["x", "id1"]);
        Assert.True(_codec.TryDecode(cursor, "tools", "a=1", out var position));
        Assert.Equal<IEnumerable<string?>>(["x", "id1"], position);
    }

    [Fact]
    public void Token_uses_id_charset_and_length()
    {
        var cursor = _codec.Encode("m", "", ["1", "a"]);
        Assert.Matches(new Regex("^[A-Za-z0-9._~-]{16,512}$"), cursor);
        var long_ = _codec.Encode("tools", "q=" + new string('z', 100), [new string('n', 120), "0193a1b2c3d4e5f60718293a4b5c6d7e"]);
        Assert.InRange(long_.Length, 16, 512);
    }

    [Fact]
    public void Longest_possible_tool_name_key_roundtrips_within_512()
    {
        var name = string.Concat(Enumerable.Repeat("\U0010FFFD", 100)); // 100 code points, 400 UTF-8 bytes
        var filter = new FilterKey().Add("q", new string('q', 100)).Add("sort", "-name").ToString();
        var cursor = _codec.Encode("tools", filter, [name, "0193a1b2c3d4e5f60718293a4b5c6d7e"]);
        Assert.InRange(cursor.Length, 16, 512);
        Assert.True(_codec.TryDecode(cursor, "tools", filter, out var position));
        Assert.Equal<IEnumerable<string?>>([name, "0193a1b2c3d4e5f60718293a4b5c6d7e"], position);
    }

    [Fact]
    public void Mixed_text_roundtrips()
    {
        string[] values = ["", "a", "é", "あ い", "\U0001F600x", "ａ", new string('z', 300)];
        foreach (var value in values)
        {
            var cursor = _codec.Encode("tools", "", [value, null, "id"]);
            Assert.True(_codec.TryDecode(cursor, "tools", "", out var position), value);
            Assert.Equal<IEnumerable<string?>>([value, null, "id"], position);
        }
    }

    [Fact]
    public void Other_endpoint_or_filter_rejected()
    {
        var cursor = _codec.Encode("tools", "a=1", ["x", "id1"]);
        Assert.False(_codec.TryDecode(cursor, "members", "a=1", out _));
        Assert.False(_codec.TryDecode(cursor, "tools", "a=2", out _));
    }

    [Fact]
    public void Another_codec_instance_rejects()
    {
        var cursor = _codec.Encode("tools", "", ["x", "id1"]);
        Assert.False(new CursorCodec().TryDecode(cursor, "tools", "", out _));
    }

    [Fact]
    public void Tampered_middle_chars_rejected()
    {
        var cursor = _codec.Encode("tools", "a=1", ["some name", "0193a1b2c3d4e5f60718293a4b5c6d7e"]);
        for (var i = 2; i < cursor.Length - 2; i++)
        {
            var changed = cursor[..i] + (cursor[i] == 'A' ? 'B' : 'A') + cursor[(i + 1)..];
            var added = cursor[..i] + 'A' + cursor[i..];
            var removed = cursor[..i] + cursor[(i + 1)..];
            Assert.False(_codec.TryDecode(changed, "tools", "a=1", out _), $"changed at {i}");
            Assert.False(_codec.TryDecode(added, "tools", "a=1", out _), $"added at {i}");
            Assert.False(_codec.TryDecode(removed, "tools", "a=1", out _), $"removed at {i}");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("a%b/aaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("....................")]
    [InlineData("aaaaaaaaaa.bbbbbbbbbbbb")]
    public void Garbage_rejected(string cursor)
    {
        Assert.False(_codec.TryDecode(cursor, "tools", "", out _));
        Assert.False(_codec.TryDecode(new string('a', 600), "tools", "", out _));
    }

    [Fact]
    public void FilterKey_sets_are_order_and_duplicate_insensitive()
    {
        var a = new FilterKey().AddSet("tag", ["b", "a", "a"]).Add("q", "x").ToString();
        var b = new FilterKey().Add("q", "x").AddSet("tag", ["a", "b"]).ToString();
        Assert.Equal(a, b);
    }

    [Fact]
    public void FilterKey_empty_set_and_null_equal_absent()
    {
        Assert.Equal(new FilterKey().ToString(), new FilterKey().AddSet("tag", []).Add("q", null).ToString());
    }

    [Fact]
    public void FilterKey_values_cannot_collide_across_names()
    {
        var a = new FilterKey().Add("a", "1;b=2").ToString();
        var b = new FilterKey().Add("a", "1").Add("b", "2").ToString();
        Assert.NotEqual(a, b);
    }
}
