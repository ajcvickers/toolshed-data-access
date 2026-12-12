using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Toolshed.Tests.Support;

/// <summary>A thin HTTP client for the Toolshed API used by the tests.</summary>
public sealed class Api(HttpClient http)
{
    public const string AdminKey = ApiFixture.AdminKey;
    public const string DefaultNow = "2026-03-01T10:00:00Z";

    public HttpClient Http => http;

    public Task<Resp> Get(string path, string? key = AdminKey, string? ifNoneMatch = null) =>
        Send(HttpMethod.Get, path, null, key, ifNoneMatch: ifNoneMatch);

    public Task<Resp> Post(string path, object? body = null, string? key = AdminKey, string? idempotencyKey = null) =>
        Send(HttpMethod.Post, path, body, key, idempotencyKey: idempotencyKey);

    public Task<Resp> Put(string path, object? body = null, string? key = AdminKey) =>
        Send(HttpMethod.Put, path, body, key);

    public Task<Resp> Patch(string path, object? body, string? key = AdminKey, string? ifMatch = null) =>
        Send(HttpMethod.Patch, path, body, key, ifMatch: ifMatch);

    public Task<Resp> Delete(string path, string? key = AdminKey, string? ifMatch = null) =>
        Send(HttpMethod.Delete, path, null, key, ifMatch: ifMatch);

    public Task<Resp> Send(HttpMethod method, string path, object? body, string? key,
        string? ifMatch = null, string? ifNoneMatch = null, string? idempotencyKey = null) =>
        Raw(method, path, body is null ? null : JsonSerializer.Serialize(body), key,
            ifMatch: ifMatch, ifNoneMatch: ifNoneMatch, idempotencyKey: idempotencyKey);

    public async Task<Resp> Raw(HttpMethod method, string path, string? rawBody, string? key,
        string contentType = "application/json", string? ifMatch = null, string? ifNoneMatch = null,
        string? idempotencyKey = null, string? authorization = null, bool expectContinue = false)
    {
        // Absolute and uncanonicalized, so a target such as /tools/. reaches the server exactly as written.
        var target = new Uri(http.BaseAddress + path.TrimStart('/'),
            new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
        using var request = new HttpRequestMessage(method, target);
        if (rawBody is not null)
        {
            request.Content = new StringContent(rawBody, Encoding.UTF8);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }
        if (expectContinue) request.Headers.ExpectContinue = true;
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        else if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (ifNoneMatch is not null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);

        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var json = default(JsonElement);
        if (text.Length > 0)
        {
            try { json = JsonDocument.Parse(text).RootElement.Clone(); }
            catch (JsonException) { }
        }
        return new Resp((int)response.StatusCode, json, response.Headers,
            response.Content.Headers.ContentType?.MediaType, text);
    }

    public async Task SetClockAsync(string now)
    {
        var r = await Put("/_test/clock", new { now }, key: null);
        if (r.Status != 204) throw new InvalidOperationException($"PUT /_test/clock failed: {r}");
    }

    public async Task ClearClockAsync()
    {
        var r = await Delete("/_test/clock", key: null);
        if (r.Status != 204) throw new InvalidOperationException($"DELETE /_test/clock failed: {r}");
    }

    /// <summary>Sets the clock, then resets all data (OPS-3).</summary>
    public async Task ResetAsync(string now = DefaultNow)
    {
        await SetClockAsync(now);
        var r = await Post("/_test/reset", key: null);
        if (r.Status != 204) throw new InvalidOperationException($"POST /_test/reset failed: {r}");
    }
}
