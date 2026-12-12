using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Unit;

public class TextTests
{
    // Unicode White_Space property (PropList.txt).
    private static readonly int[] WhiteSpace =
    [
        0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x20, 0x85, 0xA0, 0x1680,
        0x2000, 0x2001, 0x2002, 0x2003, 0x2004, 0x2005, 0x2006, 0x2007, 0x2008, 0x2009, 0x200A,
        0x2028, 0x2029, 0x202F, 0x205F, 0x3000,
    ];

    [Fact]
    public void GEN10_trim_removes_every_unicode_white_space_character()
    {
        foreach (var cp in WhiteSpace)
        {
            var ws = char.ConvertFromUtf32(cp);
            Assert.Equal("a b", Text.Trim(ws + "a b" + ws));
        }
    }

    [Theory]
    [InlineData(0x200B)]
    [InlineData(0xFEFF)]
    [InlineData(0x180E)]
    public void GEN10_trim_keeps_non_white_space_format_characters(int cp)
    {
        var s = char.ConvertFromUtf32(cp) + "a";
        Assert.Equal(s, Text.Trim(s));
    }

    [Fact]
    public void GEN10_length_counts_code_points()
    {
        Assert.Equal(1, Text.CodePoints("😀"));
        Assert.Equal(3, Text.CodePoints("aé😀"));
    }
}
