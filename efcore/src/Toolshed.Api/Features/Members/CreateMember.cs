using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>MEM-1: POST /members (admin).</summary>
public static class CreateMember
{
    public sealed record MemberWithKeyDto(
        string Id, string Email, string DisplayName, string Role, string Status, long BalanceCents, string CreatedAt,
        string ApiKey);

    public static async Task<Reply> Handle(HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var body = await JsonBody.ReadAsync(http);
        if (!body.IsObject) return Problems.InvalidBody();

        var errors = new Errors();
        var email = MemberRules.ReadEmail(body, errors);
        var displayName = MemberRules.ReadDisplayName(body, errors);
        var role = body.Enum<Role>("role", errors);
        if (errors.Any) return Problems.Validation(errors);

        var apiKey = ApiKeys.Generate();
        var member = new Member
        {
            Id = Ids.New(),
            Email = email.Value,
            EmailLower = Text.Lower(email.Value),
            DisplayName = displayName.Value,
            DisplayNameLower = Text.Lower(displayName.Value),
            Role = role.Ok ? role.Value : Role.Member,
            Status = MemberStatus.Active,
            ApiKeyHash = ApiKeys.Hash(apiKey),
            CreatedAt = ctx.Now,
        };
        db.Members.Add(member);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException e) when (DbErrors.IsUniqueViolation(e, "ix_members_email_lower"))
        {
            return Problems.Of(ProblemType.DuplicateEmail);
        }

        var dto = MemberDto.From(new MemberRow(member, 0));
        return Reply.Created(
            new MemberWithKeyDto(dto.Id, dto.Email, dto.DisplayName, dto.Role, dto.Status, dto.BalanceCents, dto.CreatedAt, apiKey),
            location: $"/members/{member.Id}",
            etag: ETags.For(member.Id, member.Version));
    }
}
