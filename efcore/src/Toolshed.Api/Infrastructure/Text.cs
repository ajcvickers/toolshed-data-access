
namespace Toolshed.Api.Infrastructure;

/// <summary>String rules of GEN-10.</summary>
public static class Text
{
    /// <summary>Length in Unicode code points.</summary>
    public static int Length(string s) => s.EnumerateRunes().Count();

    /// <summary>Removes leading and trailing White_Space characters (char.IsWhiteSpace is exactly that set).</summary>
    public static string Trim(string s) => s.Trim();

    /// <summary>Unicode simple lower-case mapping, without locale rules.</summary>
    public static string Lower(string s) => s.ToLowerInvariant();
}
