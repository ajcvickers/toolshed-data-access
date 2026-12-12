using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Toolshed.Api.Infrastructure;

/// <summary>The <c>Idempotency-Key</c> request header (IDEM-1).</summary>
public static class IdempotencyKey
{
    public const string Header = "Idempotency-Key";

    /// <summary>The key, and whether it is invalid. A valid key is 1–100 characters in 0x21–0x7E.</summary>
    public static (string? Key, bool Invalid) Read(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(Header, out var values)) return (null, false);
        var key = values.ToString();
        var valid = key.Length is >= 1 and <= 100 && key.All(c => c is >= '!' and <= '~');
        return valid ? (key, false) : (null, true);
    }

    /// <summary>Reports an invalid key together with the body's validation errors.</summary>
    public static void AddErrorIfInvalid(HttpRequest request, ValidationErrors errors)
    {
        if (Read(request).Invalid) errors.Add(Header, "Must be 1 to 100 printable ASCII characters.");
    }
}

/// <summary>
/// Idempotent request handling (§7). The first request with a key claims it, and its response is stored in the same
/// transaction as its effects, so either both commit or neither does. A repeat with the same fingerprint gets the
/// stored response; a different fingerprint is rejected; a repeat that arrives while the first is still running gets
/// 409. Keys are scoped to the caller and expire 24 hours after arrival.
/// </summary>
/// <remarks>
/// <para>
/// While a request runs, its connection holds a session advisory lock on the key. A record still marked
/// <c>in-progress</c> whose lock is free was left by a request that died (a crash or a lost connection releases the
/// lock), so the next request with that key takes it over rather than getting 409 until the key expires.
/// </para>
/// <para>
/// Every claim, including a takeover, gets its own <c>claim_id</c>, and storing or releasing a claim matches on it.
/// So a request that died but is still unwinding can never release or overwrite the claim of the request that took
/// its key over.
/// </para>
/// </remarks>
public sealed class Idempotency(NpgsqlDataSource dataSource, AppClock clock, ILogger<Idempotency> logger)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// How long a request waits for the claim of a request that holds its key's lock but hasn't written its claim yet
    /// (two statements' time), so that the fingerprints can be compared (IDEM-3).
    /// </summary>
    private static readonly TimeSpan ClaimWait = TimeSpan.FromSeconds(2);

    private const string HandlerSavepoint = "idempotent_handler";

    /// <summary>
    /// Runs <paramref name="handler"/> in a transaction, under the request's idempotency key if it has a valid one
    /// (GEN-8 step 2). The handler works on the connection and transaction it is given and does not commit.
    /// Problems the handler throws become stored responses, with the handler's writes rolled back; 5xx responses and
    /// unexpected exceptions roll everything back and release the key.
    /// </summary>
    public async Task<ApiResult> RunAsync(
        HttpContext http, RequestBody body, Caller caller,
        Func<NpgsqlConnection, NpgsqlTransaction, Task<ApiResult>> handler)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        var (key, _) = IdempotencyKey.Read(http.Request);
        if (key is null)
        {
            await using var tx = await conn.BeginTransactionAsync();
            var result = await handler(conn, tx);
            if (result.Status < 500) await tx.CommitAsync();
            return result;
        }

        var fingerprint = CanonicalJson.Fingerprint(http.Request.Method, http.Request.Path.Value ?? "", body);
        var keyLock = new KeyLock(conn, LockId(caller.Id, key));
        try
        {
            var claim = await ClaimAsync(conn, keyLock, caller.Id, key, fingerprint);
            return claim.Replay ?? await RunClaimedAsync(conn, caller.Id, key, claim.ClaimId, handler);
        }
        finally
        {
            await keyLock.ReleaseAsync(logger);
        }
    }

    private async Task<ApiResult> RunClaimedAsync(
        NpgsqlConnection conn, string memberId, string key, Guid claimId,
        Func<NpgsqlConnection, NpgsqlTransaction, Task<ApiResult>> handler)
    {
        var stored = false;
        try
        {
            await using var tx = await conn.BeginTransactionAsync();
            await tx.SaveAsync(HandlerSavepoint);
            ApiResult result;
            try
            {
                result = await handler(conn, tx);
            }
            catch (ProblemException problem)
            {
                await tx.RollbackAsync(HandlerSavepoint);
                result = ApiResult.FromProblem(problem);
            }

            if (result.Status >= 500) return result;

            var updated = await conn.ExecAsync("""
                UPDATE idempotency_records
                SET state = 'complete', status_code = @status, body = @body, location = @location, content_type = @contentType
                WHERE member_id = @memberId AND key = @key AND claim_id = @claimId
                """, tx, ("status", result.Status), ("body", result.SerializeBody()), ("location", result.Location),
                ("contentType", result.ContentType), ("memberId", memberId), ("key", key), ("claimId", claimId));
            // Never commit effects whose response could not be stored: a retry would repeat them.
            if (updated != 1) throw new InvalidOperationException($"The claim on idempotency key '{key}' was lost.");

            await tx.CommitAsync();
            stored = true;
            return result;
        }
        finally
        {
            if (!stored) await ReleaseAsync(memberId, key, claimId);
        }
    }

    private sealed record Claim(Guid ClaimId, ApiResult? Replay);

    /// <summary>
    /// Claims the key, committing an <c>in-progress</c> record, or returns the response a repeat gets. The
    /// fingerprint is compared first (IDEM-3), so a different request gets 422 even while the first is running.
    /// </summary>
    private async Task<Claim> ClaimAsync(NpgsqlConnection conn, KeyLock keyLock, string memberId, string key, string fingerprint)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            await keyLock.TryAcquireAsync();
            var now = clock.Now;
            await using (var reader = await conn.Sql("""
                             SELECT fingerprint, created_at, state, status_code, body, location, content_type, claim_id
                             FROM idempotency_records WHERE member_id = @memberId AND key = @key
                             """, null, ("memberId", memberId), ("key", key)).ExecuteReaderAsync())
            {
                if (await reader.ReadAsync() && now < reader.GetFieldValue<DateTimeOffset>(1) + Lifetime)
                {
                    if (reader.GetString(0) != fingerprint) throw Problems.IdempotencyKeyReuse();
                    if (reader.GetString(2) == "complete")
                        return new Claim(Guid.Empty, new ApiResult(reader.GetInt32(3), Location: reader.Get<string>("location"),
                            ContentType: reader.Get<string>("content_type") ?? "application/json")
                        {
                            RawBody = reader.Get<byte[]>("body"),
                        });

                    // In progress: still running if its lock is held, otherwise abandoned, and now ours.
                    if (!keyLock.Held) throw Problems.Conflict(ProblemTypes.IdempotencyKeyInProgress);
                    var abandoned = reader.GetGuid(7);
                    await reader.DisposeAsync();
                    return new Claim(await TakeOverAsync(conn, memberId, key, abandoned), null);
                }
            }

            if (keyLock.Held)
            {
                // New, or expired (IDEM-5) and so usable again as if new.
                var claimId = Guid.NewGuid();
                await conn.ExecAsync("""
                    INSERT INTO idempotency_records (member_id, key, fingerprint, created_at, state, claim_id)
                    VALUES (@memberId, @key, @fingerprint, @now, 'in-progress', @claimId)
                    ON CONFLICT (member_id, key) DO UPDATE
                    SET fingerprint = EXCLUDED.fingerprint, created_at = EXCLUDED.created_at, state = 'in-progress',
                        status_code = NULL, body = NULL, location = NULL, content_type = NULL, claim_id = EXCLUDED.claim_id
                    """, null, ("memberId", memberId), ("key", key), ("fingerprint", fingerprint), ("now", now),
                    ("claimId", claimId));
                return new Claim(claimId, null);
            }

            // Another request holds the key's lock but hasn't written its claim yet. Wait for the claim, so that a
            // different body gets 422 rather than 409 (IDEM-3).
            if (waited.Elapsed > ClaimWait) throw Problems.Conflict(ProblemTypes.IdempotencyKeyInProgress);
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }
    }

    /// <summary>Gives an abandoned claim a new claim id, keeping its arrival time (IDEM-5 counts from the first request).</summary>
    private static async Task<Guid> TakeOverAsync(NpgsqlConnection conn, string memberId, string key, Guid abandoned)
    {
        var claimId = Guid.NewGuid();
        await conn.ExecAsync("""
            UPDATE idempotency_records SET claim_id = @claimId
            WHERE member_id = @memberId AND key = @key AND claim_id = @abandoned AND state = 'in-progress'
            """, null, ("claimId", claimId), ("memberId", memberId), ("key", key), ("abandoned", abandoned));
        return claimId;
    }

    /// <summary>Deletes the records that have expired (<c>now >= arrival + 24 h</c>); returns how many.</summary>
    public async Task<int> PurgeExpiredAsync(CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        return await conn.ExecAsync("DELETE FROM idempotency_records WHERE created_at <= @cutoff", null,
            ("cutoff", clock.Now - Lifetime));
    }

    /// <summary>Deletes a claim that stored nothing, so that the key can be used again at once.</summary>
    private async Task ReleaseAsync(string memberId, string key, Guid claimId)
    {
        // A fresh connection: the request's own may be why it failed.
        await using var conn = await dataSource.OpenConnectionAsync(CancellationToken.None);
        await conn.ExecAsync("""
            DELETE FROM idempotency_records
            WHERE member_id = @memberId AND key = @key AND claim_id = @claimId AND state = 'in-progress'
            """, null, ("memberId", memberId), ("key", key), ("claimId", claimId));
    }

    /// <summary>The advisory lock id of a caller's key: 64 bits of its SHA-256.</summary>
    private static long LockId(string memberId, string key) =>
        BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes(memberId + "\n" + key)));

    /// <summary>The session advisory lock that marks a key's request as running.</summary>
    private sealed class KeyLock(NpgsqlConnection conn, long id)
    {
        public bool Held { get; private set; }

        public async Task TryAcquireAsync()
        {
            if (!Held) Held = await conn.ScalarAsync<bool>("SELECT pg_try_advisory_lock(@id)", null, ("id", id));
        }

        /// <summary>
        /// Unlocks, without failing the request: the response is already decided, and a lock that can't be released
        /// (say, the connection broke) dies with its session.
        /// </summary>
        public async Task ReleaseAsync(ILogger logger)
        {
            if (!Held) return;
            try
            {
                await conn.ExecAsync("SELECT pg_advisory_unlock(@id)", null, ("id", id));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not release an idempotency key lock; it ends with its session.");
            }
        }
    }
}
