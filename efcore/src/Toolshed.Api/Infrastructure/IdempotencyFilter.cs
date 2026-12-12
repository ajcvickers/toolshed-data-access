using System.Buffers.Binary;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Toolshed.Api.Data;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// IDEM-1..6 for endpoints declared <see cref="AccessEndpoints.WithIdempotency"/>; handlers need no code of their
/// own. The request pipeline runs it after authentication and before the access checks (GEN-8 step 2).
/// <para>
/// A request with a valid key uses one database connection throughout, opened only after its body has been read:
/// </para>
/// <list type="number">
/// <item>The claim (the key with the request's fingerprint) is inserted and committed first, so a concurrent request
/// with the same key always finds it and compares fingerprints (IDEM-3).</item>
/// <item>"In progress" is a session advisory lock on the key, held by the request processing it on its own
/// connection (IDEM-4). A claim that is not completed and whose lock nobody holds was left by a request that died
/// (its connection, and the lock, went with it); the next request with the key takes it over.</item>
/// <item>The work runs in a transaction the handler joins (<see cref="UnitOfWork.BeginWorkAsync"/>), and the response
/// is stored in that transaction, so it commits together with the work or not at all.</item>
/// </list>
/// </summary>
public sealed class IdempotencyFilter(ILogger<IdempotencyFilter> logger) : IEndpointFilter
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private const string HandlerSavepoint = "idempotent_handler";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var header = http.Request.Headers[Idempotency.HeaderName];
        if (header.Count == 0) return await next(context);

        // The body is read before any database connection is taken, so a slow upload never holds one.
        var body = await JsonBody.BytesAsync(http);
        var db = http.RequestServices.GetRequiredService<ToolshedDb>();
        return header.Count == 1 && IsValidKey(header[0]!)
            ? await RunWithKeyAsync(context, next, db, header[0]!, body)
            : await RunWithInvalidKeyAsync(context, next, db);
    }

    /// <summary>IDEM-1: 1 to 100 characters, each in 0x21–0x7E.</summary>
    public static bool IsValidKey(string key) => key.Length is >= 1 and <= 100 && key.All(c => c is >= '!' and <= '~');

    /// <summary>IDEM-2: method, path as received (without query) and body — as canonical JSON, or raw bytes if not JSON.</summary>
    public static string Fingerprint(string method, string path, byte[] body)
    {
        string content;
        try
        {
            using var document = JsonDocument.Parse(body, JsonBody.DocumentOptions);
            content = "J" + CanonicalJson.Write(document.RootElement);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            content = "B" + Convert.ToBase64String(body);
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{method}\n{path}\n{content}")));
    }

    /// <summary>
    /// IDEM-1 and GEN-8: an invalid key is a validation error (step 7), reported together with the body's errors. Only
    /// the steps before it keep their response: the access checks (steps 3–5, whichever status they use) and the
    /// preconditions (step 6: 428, 412). A business rule's response, even a 403 such as RES-3 rule 2, gives way. The
    /// handler's transaction is always rolled back, so nothing it would have done is kept.
    /// </summary>
    private static async Task<object?> RunWithInvalidKeyAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next, ToolshedDb db)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await next(context);
        await transaction.RollbackAsync();
        var ctx = context.HttpContext.RequestServices.GetRequiredService<RequestContext>();
        if (result is not Reply reply || ctx.AccessDenied || reply.Status is 412 or 428) return result;

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [Idempotency.HeaderName] = [Idempotency.InvalidKeyMessage],
        };
        foreach (var (key, messages) in reply.ValidationErrors ?? new Dictionary<string, string[]>()) errors[key] = messages;
        return Problems.Validation(errors);
    }

    private async Task<object?> RunWithKeyAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next,
        ToolshedDb db, string key, byte[] body)
    {
        var http = context.HttpContext;
        var ctx = http.RequestServices.GetRequiredService<RequestContext>();
        var memberId = ctx.Caller.Id;
        var fingerprint = Fingerprint(http.Request.Method, RawPath(http), body);
        var lockId = LockId(memberId, key);
        var locked = false;

        // One connection for the claim, the lock and the work: the session lock lives exactly as long as it does.
        await db.Database.OpenConnectionAsync();
        try
        {
            var record = await ClaimAsync(db, memberId, key, fingerprint, ctx.Now);
            if (record is null) return Problems.Of(ProblemType.IdempotencyKeyInProgress); // released as we looked
            // IDEM-3: the fingerprint is compared first, even while the first request is still in progress.
            if (record.Fingerprint != fingerprint) return Problems.Of(ProblemType.IdempotencyKeyReuse);
            if (record.Completed) return new StoredResponse(record);

            locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({lockId}) AS \"Value\"").SingleAsync();
            if (!locked) return Problems.Of(ProblemType.IdempotencyKeyInProgress); // IDEM-4

            // The key's previous holder may have finished, or given its claim up, between our read and our lock.
            record = await ReadAsync(db, memberId, key);
            if (record is { Completed: true })
                return record.Fingerprint == fingerprint ? new StoredResponse(record) : Problems.Of(ProblemType.IdempotencyKeyReuse);
            if (record is null) await ClaimAsync(db, memberId, key, fingerprint, ctx.Now);
            else if (record.Fingerprint != fingerprint) return Problems.Of(ProblemType.IdempotencyKeyReuse);

            return await RunWorkAsync(context, next, db, memberId, key);
        }
        finally
        {
            await ReleaseAsync(db, lockId, locked, key);
        }
    }

    /// <summary>Runs the handler and stores its response in the same transaction (IDEM-2).</summary>
    private async Task<object?> RunWorkAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next,
        ToolshedDb db, string memberId, string key)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await transaction.CreateSavepointAsync(HandlerSavepoint);
        object? result;
        try
        {
            result = await next(context);
        }
        catch
        {
            await AbandonAsync(db, transaction, memberId, key);
            throw;
        }

        if (result is Reply { Status: < 500 } reply)
        {
            // Error responses have no side effects; undo anything a failed save may have left in the transaction.
            if (reply.Status >= 400) await transaction.RollbackToSavepointAsync(HandlerSavepoint);
            await CompleteAsync(db, memberId, key, reply);
            await transaction.CommitAsync();
        }
        else
        {
            await AbandonAsync(db, transaction, memberId, key); // 5xx responses are not stored
        }
        return result;
    }

    private static string RawPath(HttpContext http)
    {
        var raw = http.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(raw)) return http.Request.PathBase + http.Request.Path;
        var query = raw.IndexOf('?', StringComparison.Ordinal);
        return query < 0 ? raw : raw[..query];
    }

    private static long LockId(string memberId, string key) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"idempotency\n{memberId}\n{key}")));

    private static Task<IdempotencyRecord?> ReadAsync(ToolshedDb db, string memberId, string key) =>
        db.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(r => r.MemberId == memberId && r.Key == key);

    /// <summary>
    /// Inserts the claim if the key is new, or takes over an expired record (IDEM-5: from then on the key is used as if
    /// new; the conditional update lets only one request take it). Each statement commits at once. Returns the
    /// record now stored for the key, or null if it was released in the meantime.
    /// </summary>
    private static async Task<IdempotencyRecord?> ClaimAsync(ToolshedDb db, string memberId, string key, string fingerprint,
        DateTimeOffset now)
    {
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO idempotency_records (member_id, key, fingerprint, completed, created_at)
            VALUES ({memberId}, {key}, {fingerprint}, false, {now})
            ON CONFLICT (member_id, key) DO NOTHING
            """);
        var record = await ReadAsync(db, memberId, key);
        if (record is not null && now >= record.CreatedAt + Lifetime)
        {
            var expiredAt = record.CreatedAt;
            await db.IdempotencyRecords
                .Where(r => r.MemberId == memberId && r.Key == key && r.CreatedAt == expiredAt)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Fingerprint, fingerprint)
                    .SetProperty(r => r.Completed, false)
                    .SetProperty(r => r.Status, (int?)null)
                    .SetProperty(r => r.ContentType, (string?)null)
                    .SetProperty(r => r.Body, (byte[]?)null)
                    .SetProperty(r => r.Location, (string?)null)
                    .SetProperty(r => r.CreatedAt, now));
            record = await ReadAsync(db, memberId, key); // ours, or the request that took it over first
        }
        return record;
    }

    /// <summary>Stores the response in the work's transaction (IDEM-2). The claim must still be there.</summary>
    private static async Task CompleteAsync(ToolshedDb db, string memberId, string key, Reply reply)
    {
        var body = reply.BodyBytes();
        var stored = await db.IdempotencyRecords
            .Where(r => r.MemberId == memberId && r.Key == key && !r.Completed)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Completed, true)
                .SetProperty(r => r.Status, reply.Status)
                .SetProperty(r => r.ContentType, reply.ContentType)
                .SetProperty(r => r.Body, body)
                .SetProperty(r => r.Location, reply.Location));
        // Without the record, a retry would repeat the work: fail (and roll the work back) instead.
        if (stored != 1) throw new InvalidOperationException($"The claim on Idempotency-Key {key} is gone.");
    }

    /// <summary>Undoes the work and gives the claim up, so the key can be used again.</summary>
    private async Task AbandonAsync(ToolshedDb db, IDbContextTransaction transaction, string memberId, string key)
    {
        try
        {
            await transaction.RollbackToSavepointAsync(HandlerSavepoint);
            await db.IdempotencyRecords.Where(r => r.MemberId == memberId && r.Key == key && !r.Completed)
                .ExecuteDeleteAsync();
            await transaction.CommitAsync();
        }
        catch (Exception e) when (e is DbException or InvalidOperationException)
        {
            // The connection is unusable. Its lock goes with it, so the next request with the key takes the claim over.
            logger.IdempotencyClaimNotReleased(e, key);
        }
    }

    /// <summary>Releases the key's lock (after the work committed or was given up) and returns the connection.</summary>
    private async Task ReleaseAsync(ToolshedDb db, long lockId, bool locked, string key)
    {
        try
        {
            if (locked) await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({lockId})");
        }
        catch (DbException e)
        {
            // A broken connection is discarded by the pool, which ends its session and its locks.
            logger.IdempotencyClaimNotReleased(e, key);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Replays a stored status, body and Location.</summary>
    private sealed class StoredResponse(IdempotencyRecord record) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) =>
            Reply.Write(httpContext.Response, record.Status!.Value, record.ContentType ?? Reply.JsonContentType,
                record.Body ?? [], record.Location, etag: null);
    }
}
