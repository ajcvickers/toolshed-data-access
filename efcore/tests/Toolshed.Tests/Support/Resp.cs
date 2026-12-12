using System.Net.Http.Headers;
using System.Text.Json;

namespace Toolshed.Tests.Support;

public sealed record Resp(int Status, JsonElement Json, HttpResponseHeaders Headers, string? MediaType, string RawBody)
{
    private const string ProblemPrefix = "https://toolshed.example/problems/";

    // GEN-6 (v0.10 C-14), checked on every response any test sees: a problem body's `status` equals the HTTP status.
    private readonly bool _problemStatusChecked = CheckProblemStatus(Status, Json, MediaType);

    private static bool CheckProblemStatus(int status, JsonElement json, string? mediaType)
    {
        if (mediaType != "application/problem+json") return true;
        Assert.True(json.ValueKind == JsonValueKind.Object && json.TryGetProperty("status", out var s)
                    && s.ValueKind == JsonValueKind.Number && s.GetInt32() == status,
            $"problem body status must equal the HTTP status {status}: {json}");
        return true;
    }

    /// <summary>The problem type slug, e.g. "not-found", or null when the body is not a problem.</summary>
    public string? ProblemType =>
        Json.ValueKind == JsonValueKind.Object && Json.TryGetProperty("type", out var t) && t.GetString() is { } s
            && s.StartsWith(ProblemPrefix, StringComparison.Ordinal)
            ? s[ProblemPrefix.Length..]
            : null;

    public string[] ErrorKeys =>
        Json.ValueKind == JsonValueKind.Object && Json.TryGetProperty("errors", out var e) && e.ValueKind == JsonValueKind.Object
            ? e.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray()
            : [];

    public string? ETag => Headers.ETag?.ToString();
    public string? Location => Headers.Location?.OriginalString;

    public string Str(string property) => Json.GetProperty(property).GetString()!;
    public long Long(string property) => Json.GetProperty(property).GetInt64();
    public JsonElement[] Items => Json.GetProperty("items").EnumerateArray().ToArray();
    /// <summary>The <c>id</c> of each item of a list response, in order.</summary>
    public string[] ItemIds => Items.Select(i => i.GetProperty("id").GetString()!).ToArray();
    public string? NextCursor => Json.GetProperty("nextCursor").GetString();

    public override string ToString() => $"{Status} {RawBody}";
}
