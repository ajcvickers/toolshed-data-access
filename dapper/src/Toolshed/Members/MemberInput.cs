using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Json;

namespace Toolshed.Members;

/// <summary>Validation of member properties shared by create (MEM-1) and patch (MEM-7).</summary>
public static class MemberInput
{
    public static readonly IReadOnlyList<string> Statuses = ["active", "suspended"];

    /// <summary>MEM-2: required, at most 254 characters, exactly one <c>@</c> with a character on each side. Not trimmed.</summary>
    public static Field<string> Email(BodyReader body)
    {
        var email = body.String("email", required: true);
        if (email.HasValue && !IsValidEmail(email.Value!))
        {
            return body.Reject<string>("email", "must be at most 254 characters with exactly one '@' between other characters");
        }
        return email;
    }

    /// <summary>MEM-3: 1–100 characters after trimming; the value returned is trimmed.</summary>
    public static Field<string> DisplayName(BodyReader body, bool required, bool nullable)
    {
        var displayName = body.String("displayName", required, nullable);
        if (!displayName.HasValue)
        {
            return displayName;
        }
        var trimmed = TextRules.Trim(displayName.Value!);
        if (TextRules.Length(trimmed) is < 1 or > 100)
        {
            return body.Reject<string>("displayName", "must be 1 to 100 characters after trimming");
        }
        return displayName with { Value = trimmed };
    }

    private static bool IsValidEmail(string email)
    {
        var at = email.IndexOf('@');
        return TextRules.Length(email) <= 254
            && at > 0
            && at < email.Length - 1
            && email.IndexOf('@', at + 1) < 0;
    }
}
