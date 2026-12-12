using Toolshed.Infrastructure;

namespace Toolshed.Tests.Unit;

public class TextRulesTests
{
    [Fact]
    public void Trim_removes_unicode_white_space_from_both_ends_only()
    {
        var padded = new string([(char)0xA0, (char)0x3000, (char)0x20]) + "a b" + new string([(char)0x20, (char)0x2029, (char)0x09, (char)0x85]);
        Assert.Equal("a b", TextRules.Trim(padded));
    }

    [Fact]
    public void Trim_keeps_characters_that_are_not_white_space()
    {
        // U+200B ZERO WIDTH SPACE and U+FEFF are not White_Space.
        var inner = (char)0x200B + "x" + (char)0xFEFF;
        Assert.Equal(inner, TextRules.Trim(" " + inner + " "));
    }

    [Fact]
    public void Length_counts_code_points()
    {
        Assert.Equal(2, TextRules.Length("😀a"));
        Assert.Equal(0, TextRules.Length(""));
    }
}
