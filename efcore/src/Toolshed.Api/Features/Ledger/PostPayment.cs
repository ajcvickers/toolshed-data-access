using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Ledger;

/// <summary>LED-4: POST /members/{id}/payments (staff); supports Idempotency-Key.</summary>
public static class PostPayment
{
    public const long MaxAmountCents = 10_000_000;

    public static async Task<Reply> Handle(string id, HttpContext http, RequestContext ctx, ToolshedDb db)
    {
        var body = await JsonBody.ReadAsync(http);
        if (!body.IsObject) return Problems.InvalidBody();

        var errors = new Errors();
        var amount = body.Integer("amountCents", errors, 1, MaxAmountCents);
        errors.RequireIfMissing("amountCents", amount);
        if (errors.Any) return Problems.Validation(errors);

        var payment = new LedgerEntry
        {
            Id = Ids.New(),
            MemberId = id,
            Type = LedgerType.Payment,
            AmountCents = -amount.Value,
            PostedAt = ctx.Now,
        };
        db.LedgerEntries.Add(payment);
        await db.SaveChangesAsync();
        return Reply.Created(LedgerEntryDto.From(payment));
    }
}
