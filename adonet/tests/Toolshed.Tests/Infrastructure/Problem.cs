using System.Text.Json;

namespace Toolshed.Tests.Infrastructure;

/// <summary>Assertions for RFC 9457 problem responses (GEN-6, GEN-7).</summary>
public static class Problem
{
    public const string TypePrefix = "https://toolshed.example/problems/";

    public static async Task<JsonElement> AssertAsync(HttpResponseMessage response, int status, string slug)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(status == (int)response.StatusCode,
            $"Expected {status} {slug} but got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonDocument.Parse(text).RootElement.Clone();
        Assert.Equal(TypePrefix + slug, body.GetProperty("type").GetString());
        Assert.Equal(status, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("title").GetString()));
        return body;
    }

    /// <summary>Asserts a 400 validation problem whose <c>errors</c> keys are exactly <paramref name="keys"/>.</summary>
    public static async Task AssertValidationAsync(HttpResponseMessage response, params string[] keys)
    {
        var body = await AssertAsync(response, 400, "validation");
        var errors = body.GetProperty("errors");
        Assert.Equal(JsonValueKind.Object, errors.ValueKind);
        var actual = errors.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(keys.Order(StringComparer.Ordinal).ToArray(), actual);
        foreach (var property in errors.EnumerateObject())
        {
            Assert.Equal(JsonValueKind.Array, property.Value.ValueKind);
            Assert.NotEmpty(property.Value.EnumerateArray());
        }
    }
}
