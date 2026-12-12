using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Toolshed.Tests.Support;

public sealed record NewMember(string Id, string Key, string ETag);

public static class ApiHelpers
{
    private static int _counter;

    public static async Task<NewMember> NewMemberAsync(this Api api, string role = "member", string? email = null,
        string? displayName = null)
    {
        var n = Interlocked.Increment(ref _counter);
        var r = await api.Post("/members", new
        {
            email = email ?? $"user{n}@example.com",
            displayName = displayName ?? $"User {n}",
            role,
        });
        if (r.Status != 201) throw new InvalidOperationException($"Creating a member failed: {r}");
        return new NewMember(r.Str("id"), r.Str("apiKey"), r.ETag!);
    }

    /// <summary>Suspends a member (as the admin).</summary>
    public static async Task SuspendAsync(this Api api, string memberId)
    {
        var etag = (await api.Get($"/members/{memberId}")).ETag;
        var r = await api.Patch($"/members/{memberId}", new { status = "suspended" }, ifMatch: etag);
        if (r.Status != 200) throw new InvalidOperationException($"Suspending failed: {r}");
    }

    public static string Repeat(string s, int count) => string.Concat(Enumerable.Repeat(s, count));

    /// <summary>A timestamp as the API writes it (GEN-4), for setting the clock.</summary>
    public static string Stamp(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>A JSON array nested <paramref name="depth"/> levels deep, e.g. <c>[[[]]]</c>.</summary>
    public static string Nested(int depth) => new string('[', depth) + new string(']', depth);

    /// <summary>The UTF-8 bytes of <paramref name="before"/> and <paramref name="after"/> with an invalid 0xFF byte between them.</summary>
    public static byte[] WithInvalidUtf8(string before, string after) =>
        [.. Encoding.UTF8.GetBytes(before), 0xFF, .. Encoding.UTF8.GetBytes(after)];

    /// <summary>POSTs raw bytes as application/json, as the admin.</summary>
    public static async Task<Resp> PostBytes(this Api api, string path, byte[] body, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + ApiFixture.AdminKey);
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        using var response = await api.Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.Length > 0 ? JsonDocument.Parse(text).RootElement.Clone() : default;
        return new Resp((int)response.StatusCode, json, response.Headers, response.Content.Headers.ContentType?.MediaType, text);
    }

    /// <summary>The <c>type</c> of each ledger entry, in order.</summary>
    public static string[] Types(IEnumerable<JsonElement> entries) =>
        entries.Select(e => e.GetProperty("type").GetString()!).ToArray();

    /// <summary>Follows <c>nextCursor</c> from the first page until it is null and returns the id of every item seen, in order.</summary>
    public static async Task<List<string>> Walk(this Api api, string baseUrl, int limit)
    {
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var page = await api.Get($"{baseUrl}{(baseUrl.Contains('?') ? "&" : "?")}limit={limit}" + (cursor is null ? "" : "&cursor=" + cursor));
            Assert.True(page.Status == 200, page.ToString());
            seen.AddRange(page.Items.Select(i => i.GetProperty("id").GetString()!));
            cursor = page.NextCursor;
            // PAGE-1 (v0.10 C-13): only the last page may hold fewer than `limit` items.
            if (cursor is not null) Assert.Equal(limit, page.Items.Length);
        } while (cursor is not null);
        return seen;
    }
}

public sealed record NewTool(string Id, string ETag, string AssetTag);

public static class ToolHelpers
{
    private static int _counter = 1000;

    public static string NextAssetTag() => $"PWR-{Interlocked.Increment(ref _counter):D4}";

    /// <summary>Creates a tool as the admin. Overrides are merged over the defaults.</summary>
    public static async Task<NewTool> NewToolAsync(this Api api, object? overrides = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["assetTag"] = NextAssetTag(),
            ["name"] = "Drill " + _counter,
            ["category"] = "power-tools",
            ["dailyFeeCents"] = 300,
            ["depositCents"] = 5000,
        };
        if (overrides is not null)
        {
            foreach (var p in overrides.GetType().GetProperties()) body[p.Name] = p.GetValue(overrides);
        }
        var r = await api.Post("/tools", body);
        if (r.Status != 201) throw new InvalidOperationException($"Creating a tool failed: {r}");
        return new NewTool(r.Str("id"), r.ETag!, r.Str("assetTag"));
    }
}

public static class ReservationHelpers
{
    public static Task<Resp> Reserve(this Api api, string toolId, string start, string end, string? key = Api.AdminKey,
        string? memberId = null) =>
        memberId is null
            ? api.Post("/reservations", new { toolId, startDate = start, endDate = end }, key: key)
            : api.Post("/reservations", new { toolId, startDate = start, endDate = end, memberId }, key: key);

    public static async Task<string> ReserveOk(this Api api, string toolId, string start, string end, string? key = Api.AdminKey,
        string? memberId = null)
    {
        var r = await api.Reserve(toolId, start, end, key, memberId);
        if (r.Status != 201) throw new InvalidOperationException($"Reserving failed: {r}");
        return r.Str("id");
    }

    public static async Task<long> BalanceAsync(this Api api, string memberId) =>
        (await api.Get($"/members/{memberId}")).Long("balanceCents");
}

public static class LoanHelpers
{
    public static Task<Resp> WalkIn(this Api api, string toolId, string memberId, string dueDate, string? key = Api.AdminKey) =>
        api.Post("/loans", new { toolId, memberId, dueDate }, key: key);

    public static async Task<string> WalkInOk(this Api api, string toolId, string memberId, string dueDate)
    {
        var r = await api.WalkIn(toolId, memberId, dueDate);
        if (r.Status != 201) throw new InvalidOperationException($"Walk-in failed: {r}");
        return r.Str("id");
    }

    public static async Task<string> CheckoutOk(this Api api, string reservationId)
    {
        var r = await api.Post("/loans", new { reservationId });
        if (r.Status != 201) throw new InvalidOperationException($"Checkout failed: {r}");
        return r.Str("id");
    }

    public static Task<Resp> Return(this Api api, string loanId, string condition = "good", string? key = Api.AdminKey) =>
        api.Post($"/loans/{loanId}/return", new { condition }, key: key);
}

public static class LedgerHelpers
{
    public static Task<Resp> Statement(this Api api, string memberId, string from = "2026-01-01", string to = "2026-12-31",
        string? key = Api.AdminKey) =>
        api.Get($"/members/{memberId}/statement?from={from}&to={to}", key: key);

    public static async Task<System.Text.Json.JsonElement[]> EntriesAsync(this Api api, string memberId) =>
        (await api.Statement(memberId)).Json.GetProperty("entries").EnumerateArray().ToArray();

    public static Task<Resp> Pay(this Api api, string memberId, object amountCents, string? key = Api.AdminKey,
        string? idempotencyKey = null) =>
        api.Post($"/members/{memberId}/payments", new { amountCents }, key: key, idempotencyKey: idempotencyKey);
}
