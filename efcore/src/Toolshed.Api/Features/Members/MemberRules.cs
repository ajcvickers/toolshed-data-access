using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>Validation shared by member create and patch (MEM-2, MEM-3).</summary>
public static class MemberRules
{
    public const int MaxEmailLength = 254;
    public const int MaxDisplayNameLength = 100;

    /// <summary>MEM-2: at most 254 code points, exactly one '@' with at least one character on each side.</summary>
    public static Input<string> ReadEmail(JsonBody body, Errors errors)
    {
        var email = body.String("email", errors);
        errors.RequireIfMissing("email", email);
        if (!email.Ok) return email;

        var value = email.Value;
        var at = value.IndexOf('@');
        if (Text.Length(value) > MaxEmailLength
            || at <= 0 || at == value.Length - 1 || value.IndexOf('@', at + 1) >= 0)
        {
            errors.Add("email", "must be at most 254 characters with exactly one '@' and text on each side.");
            return Input<string>.Invalid;
        }
        return email;
    }

    /// <summary>MEM-3: 1–100 code points after trimming; returns the trimmed value. Null is always an error.</summary>
    public static Input<string> ReadDisplayName(JsonBody body, Errors errors)
    {
        var name = body.String("displayName", errors);
        if (name.Missing)
        {
            errors.Add("displayName", "is required.");
            return Input<string>.Invalid;
        }
        if (!name.Ok) return name;

        var trimmed = Text.Trim(name.Value);
        var length = Text.Length(trimmed);
        if (length is < 1 or > MaxDisplayNameLength)
        {
            errors.Add("displayName", "must be 1 to 100 characters after trimming.");
            return Input<string>.Invalid;
        }
        return Input<string>.Of(trimmed);
    }
}
