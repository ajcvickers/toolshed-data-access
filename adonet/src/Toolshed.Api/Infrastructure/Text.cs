namespace Toolshed.Api.Infrastructure;

/// <summary>String rules of GEN-10.</summary>
public static class Text
{
    /// <summary>Length in Unicode code points.</summary>
    public static int CodePoints(string s) => s.EnumerateRunes().Count();

    /// <summary>
    /// Removes leading and trailing Unicode <c>White_Space</c> characters. <see cref="char.IsWhiteSpace(char)"/>
    /// matches that property exactly (verified by TextTests).
    /// </summary>
    public static string Trim(string s) => s.Trim();
}
