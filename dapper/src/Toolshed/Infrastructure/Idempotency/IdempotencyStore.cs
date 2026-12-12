using Dapper;
using Npgsql;

namespace Toolshed.Infrastructure.Idempotency;

/// <summary>A request's claim on its key: who, which key, the request's fingerprint and when it arrived (IDEM-2, IDEM-5).</summary>
public sealed record IdempotencyClaim(string MemberId, string Key, byte[] Fingerprint, DateTime ArrivedAt);

/// <summary>A response as stored for replay.</summary>
public sealed record StoredResponse(int Status, string? ContentType, byte[] Body, string? Location);

/// <summary>A key's record as another request with the same key finds it.</summary>
public sealed record StoredKey(byte[] Fingerprint, bool Completed, int? Status, string? ContentType, byte[]? Body, string? Location)
{
    public StoredResponse Response => new(Status!.Value, ContentType, Body ?? [], Location);
}

/// <summary>The SQL behind §7. Keys live in <c>idempotency_keys</c>, one row per (member, key).</summary>
public static class IdempotencyStore
{
    /// <summary>
    /// Claims the key in its own committed statement, so other requests see the claim (and its fingerprint) at once.
    /// Returns <c>null</c> when claimed, or the record that holds the key. A key whose record is 24 hours old or more is
    /// free again (IDEM-5).
    /// </summary>
    public static async Task<StoredKey?> ClaimOrFindAsync(NpgsqlConnection connection, IdempotencyClaim claim)
    {
        // A released claim can vanish between the two statements; then the key is free again, so try once more.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var claimed = await connection.ExecuteScalarAsync<int?>("""
                insert into idempotency_keys (member_id, key, fingerprint, arrived_at, completed)
                values (@MemberId, @Key, @Fingerprint, @ArrivedAt, false)
                on conflict (member_id, key) do update
                set fingerprint = excluded.fingerprint, arrived_at = excluded.arrived_at, completed = false,
                    status = null, content_type = null, body = null, location = null
                where idempotency_keys.arrived_at + interval '24 hours' <= excluded.arrived_at
                returning 1
                """, claim);
            if (claimed is not null)
            {
                return null;
            }
            var stored = await connection.QuerySingleOrDefaultAsync<StoredKey>("""
                select fingerprint, completed, status, content_type, body, location
                from idempotency_keys where member_id = @MemberId and key = @Key
                """, claim);
            if (stored is not null)
            {
                return stored;
            }
        }
        throw new InvalidOperationException("The idempotency key could not be claimed.");
    }

    /// <summary>
    /// Stores the response for the claim. On a connection with an open transaction, Npgsql runs the statement inside it
    /// whether or not <paramref name="transaction"/> is passed: to store a response on its own (a 4xx), roll the
    /// transaction back first.
    /// </summary>
    public static Task CompleteAsync(
        NpgsqlConnection connection, IdempotencyClaim claim, StoredResponse response, NpgsqlTransaction? transaction = null) =>
        connection.ExecuteAsync("""
            update idempotency_keys
            set completed = true, status = @Status, content_type = @ContentType, body = @Body, location = @Location
            where member_id = @MemberId and key = @Key and arrived_at = @ArrivedAt
            """,
            new { claim.MemberId, claim.Key, claim.ArrivedAt, response.Status, response.ContentType, response.Body, response.Location },
            transaction);

    /// <summary>Deletes the claim (not a newer one, and not a completed one), so the key can be used again.</summary>
    public static Task ReleaseAsync(NpgsqlConnection connection, IdempotencyClaim claim) =>
        connection.ExecuteAsync(
            "delete from idempotency_keys where member_id = @MemberId and key = @Key and arrived_at = @ArrivedAt and not completed",
            claim);

    /// <summary>
    /// At startup: no request is in flight, so an unfinished claim belongs to a request that died with the previous server
    /// (the run contract runs one server per database). Deleting it frees the key instead of leaving it "in progress"
    /// until it expires.
    /// </summary>
    public static Task ForgetUnfinishedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction) =>
        connection.ExecuteAsync("delete from idempotency_keys where not completed", transaction: transaction);
}
