using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Infrastructure;

public class TextTests
{
    private static string Chars(params int[] codePoints) => string.Concat(codePoints.Select(char.ConvertFromUtf32));

    [Fact]
    public void Length_counts_code_points() => Assert.Equal(1, Text.Length(Chars(0x1F600)));

    [Fact]
    public void Trim_uses_unicode_whitespace() =>
        Assert.Equal("a", Text.Trim(Chars(0x00A0, 0x3000) + "a" + Chars(0x2029, 0x0085)));

    [Fact]
    public void Lower_uses_simple_mapping() => Assert.Equal(Chars(0xE9) + "clair", Text.Lower(Chars(0xC9) + "CLAIR"));

    [Fact]
    public void Lower_handles_supplementary_characters() => Assert.Equal(Chars(0x10428), Text.Lower(Chars(0x10400)));
}
