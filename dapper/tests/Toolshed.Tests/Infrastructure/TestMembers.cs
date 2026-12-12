using System.Net.Http.Json;

namespace Toolshed.Tests.Infrastructure;

/// <summary>A member created through the API, with the key it was issued.</summary>
public sealed record TestMember(string Id, string ApiKey, string ETag, string Email);

public static class TestMembers
{
    /// <summary>Creates a member as the admin (MEM-1). The default email is unique per call.</summary>
    public static async Task<TestMember> CreateMemberAsync(
        this ToolshedApp app, string role = "member", string? email = null, string displayName = "Test Member")
    {
        email ??= $"m-{Guid.NewGuid():N}@example.com";
        var response = await app.Admin().PostAsJsonAsync("/members", new { email, displayName, role });
        Assert.True(201 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        return new TestMember(
            body.GetProperty("id").GetString()!, body.GetProperty("apiKey").GetString()!, response.Headers.ETag!.Tag, email);
    }

    public static HttpClient As(this ToolshedApp app, TestMember member) => app.WithKey(member.ApiKey);

    /// <summary>Sends <paramref name="json"/> verbatim as <c>application/json</c>.</summary>
    public static Task<HttpResponseMessage> SendJsonAsync(
        this HttpClient client, HttpMethod method, string path, string json, string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return client.SendAsync(request);
    }

    /// <summary>Sends a JSON merge patch with an optional <c>If-Match</c>.</summary>
    public static Task<HttpResponseMessage> PatchJsonAsync(
        this HttpClient client, string path, string json, string? ifMatch, string mediaType = "application/merge-patch+json")
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, path)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8)
            {
                Headers = { ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(mediaType) },
            },
        };
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return client.SendAsync(request);
    }

    /// <summary>The member's current ETag, read by the admin.</summary>
    public static async Task<string> ETagOfAsync(this ToolshedApp app, string memberId) =>
        (await app.Admin().GetAsync($"/members/{memberId}")).Headers.ETag!.Tag;

    /// <summary>Sets a member's status as the admin (MEM-7).</summary>
    public static async Task SetStatusAsync(this ToolshedApp app, string memberId, string status)
    {
        var response = await app.Admin().PatchJsonAsync(
            $"/members/{memberId}", $$"""{"status":"{{status}}"}""", await app.ETagOfAsync(memberId));
        Assert.True(200 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
