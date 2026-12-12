using Npgsql;
using Toolshed.Api.Features.Members;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Ledger;

/// <summary>LED-4: staff record a payment, which posts a credit to the member's ledger.</summary>
public static class Payments
{
    public const long MaxAmountCents = 10_000_000;

    /// <summary>Handles POST /members/{id}/payments after authentication. Runs in the transaction <see cref="Idempotency"/> gives it, and returns the result for storage.</summary>
    public static async Task<ApiResult> HandleAsync(
        HttpRequest request, Caller caller, RequestBody body, string memberId, AppClock clock,
        NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        await MemberVisibility.LoadAsync(conn, caller, memberId, tx);
        Guard.Role(caller, Role.Staff);
        Guard.NotSuspended(caller);

        var errors = new ValidationErrors();
        IdempotencyKey.AddErrorIfInvalid(request, errors);
        var amount = body.Reader(errors).RequiredInteger("amountCents", 1, MaxAmountCents);
        errors.ThrowIfAny();

        var entry = new LedgerEntryResponse(Ids.NewId(), memberId, LedgerTypes.Payment, -amount!.Value, clock.Now, null, null, null);
        await LedgerQueries.InsertAsync(conn, tx, entry);
        return ApiResult.Created(entry);
    }
}
