using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Toolshed.Tests.Infrastructure;

/// <summary>Thin HTTP helper for black-box style tests.</summary>
public sealed class ApiClient(Func<HttpClient> client)
{
    public const string AdminKey = ApiFixture.AdminKey;

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? apiKey = null,
        object? json = null,
        string? rawBody = null,
        IDictionary<string, string>? headers = null,
        string contentType = "application/json")
    {
        using var request = new HttpRequestMessage(method, path);
        if (apiKey is not null)
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
        if (headers is not null)
            foreach (var (name, value) in headers)
                request.Headers.TryAddWithoutValidation(name, value);

        var body = rawBody ?? (json is null ? null : JsonSerializer.Serialize(json));
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }

        var response = await client().SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    /// <summary>Sends a raw byte body (for bodies that are not valid UTF-8).</summary>
    public async Task<HttpResponseMessage> SendBytesAsync(HttpMethod method, string path, string? apiKey, byte[] body,
        IDictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
        if (apiKey is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
        if (headers is not null)
            foreach (var (name, value) in headers)
                request.Headers.TryAddWithoutValidation(name, value);
        var response = await client().SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    public Task<HttpResponseMessage> GetAsync(string path, string? apiKey = null, IDictionary<string, string>? headers = null) =>
        SendAsync(HttpMethod.Get, path, apiKey, headers: headers);

    public Task<HttpResponseMessage> PostAsync(string path, string? apiKey = null, object? json = null, string? rawBody = null, IDictionary<string, string>? headers = null) =>
        SendAsync(HttpMethod.Post, path, apiKey, json, rawBody, headers);

    public Task<HttpResponseMessage> PutAsync(string path, string? apiKey = null, object? json = null, string? rawBody = null, IDictionary<string, string>? headers = null) =>
        SendAsync(HttpMethod.Put, path, apiKey, json, rawBody, headers);

    public Task<HttpResponseMessage> PatchAsync(string path, string? apiKey = null, object? json = null, string? rawBody = null, IDictionary<string, string>? headers = null) =>
        SendAsync(HttpMethod.Patch, path, apiKey, json, rawBody, headers, "application/merge-patch+json");

    public Task<HttpResponseMessage> DeleteAsync(string path, string? apiKey = null, IDictionary<string, string>? headers = null) =>
        SendAsync(HttpMethod.Delete, path, apiKey, headers: headers);

    public async Task ResetAsync() => await ExpectAsync(await PostAsync("/_test/reset"), 204);

    public async Task SetClockAsync(DateTimeOffset now) => await ExpectAsync(
        await PutAsync("/_test/clock", json: new { now = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture) }), 204);

    public async Task ClearClockAsync() => await ExpectAsync(await SendAsync(HttpMethod.Delete, "/_test/clock"), 204);

    /// <summary>Fails with the response body when the status is not the expected one.</summary>
    public static async Task<HttpResponseMessage> ExpectAsync(HttpResponseMessage response, int status)
    {
        if ((int)response.StatusCode != status)
            Assert.Fail($"Expected {status} but got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response;
    }

    /// <summary>Creates a member as the admin and returns its id and API key.</summary>
    public async Task<(string Id, string Key)> CreateMemberAsync(string role = "member", string? email = null, string displayName = "Pat")
    {
        var response = await ExpectAsync(await PostAsync("/members", AdminKey,
            new { email = email ?? UniqueEmail(), displayName, role }), 201);
        var body = await JsonAsync(response);
        return (body.GetProperty("id").GetString()!, body.GetProperty("apiKey").GetString()!);
    }

    public static string UniqueEmail() => $"m{Guid.NewGuid():N}@example.com";

    public async Task<string> ETagOfAsync(string path, string key = AdminKey) =>
        (await ExpectAsync(await GetAsync(path, key), 200)).Headers.ETag!.ToString();

    public async Task<JsonElement> GetJsonAsync(string path, string key = AdminKey) =>
        await JsonAsync(await ExpectAsync(await GetAsync(path, key), 200));

    /// <summary>Suspends a member as the admin.</summary>
    public async Task SuspendAsync(string memberId)
    {
        var etag = await ETagOfAsync($"/members/{memberId}");
        await ExpectAsync(await PatchAsync($"/members/{memberId}", AdminKey, new { status = "suspended" },
            headers: new Dictionary<string, string> { ["If-Match"] = etag }), 200);
    }

    public static Dictionary<string, string> IfMatch(string etag) => new() { ["If-Match"] = etag };

    private static int _assetTagCounter = 100000;

    public static string UniqueAssetTag() => $"TST-{Interlocked.Increment(ref _assetTagCounter)}";

    /// <summary>The JSON body of a valid tool, with <paramref name="overrides"/> applied on top.</summary>
    public static Dictionary<string, object?> ToolBody(object? overrides = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["assetTag"] = UniqueAssetTag(),
            ["name"] = "Drill",
            ["category"] = "power-tools",
            ["dailyFeeCents"] = 300,
            ["depositCents"] = 5000,
        };
        if (overrides is not null)
            foreach (var property in JsonSerializer.SerializeToElement(overrides).EnumerateObject())
                body[property.Name] = property.Value;
        return body;
    }

    /// <summary>Creates a tool as the admin and returns its JSON.</summary>
    public async Task<JsonElement> CreateToolAsync(object? overrides = null) =>
        await JsonAsync(await ExpectAsync(await PostAsync("/tools", AdminKey, ToolBody(overrides)), 201));

    /// <summary>Creates a reservation and returns its JSON (expects 201).</summary>
    public async Task<JsonElement> ReserveAsync(string key, string toolId, string start, string end, string? memberId = null) =>
        await JsonAsync(await ExpectAsync(await PostAsync("/reservations", key,
            new { toolId, startDate = start, endDate = end, memberId }), 201));

    public static string Id(JsonElement resource) => resource.GetProperty("id").GetString()!;

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text).RootElement.Clone();
    }
}
