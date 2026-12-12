using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>Member property rules shared by create (MEM-1) and patch (MEM-7).</summary>
public static class MemberValidation
{
    /// <summary>MEM-2: required, at most 254 code points, exactly one '@' with something on each side.</summary>
    public static string? Email(BodyReader body)
    {
        var email = body.RequiredString("email");
        if (email is null) return null;
        var at = email.IndexOf('@');
        var valid = Text.CodePoints(email) <= 254
            && at > 0 && at < email.Length - 1 && email.IndexOf('@', at + 1) < 0;
        if (valid) return email;
        body.Error("email", "Must be an email address of at most 254 characters.");
        return null;
    }

    /// <summary>MEM-3: required, 1–100 code points after trimming; returns the trimmed value.</summary>
    public static string? DisplayName(BodyReader body)
    {
        var raw = body.RequiredString("displayName");
        if (raw is null) return null;
        var trimmed = Text.Trim(raw);
        if (Text.CodePoints(trimmed) is >= 1 and <= 100) return trimmed;
        body.Error("displayName", "Must be 1 to 100 characters after trimming.");
        return null;
    }
}
