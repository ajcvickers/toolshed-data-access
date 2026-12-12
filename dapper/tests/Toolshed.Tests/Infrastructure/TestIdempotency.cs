namespace Toolshed.Tests.Infrastructure;

public static class TestIdempotency
{
    /// <summary>POSTs <paramref name="json"/> with an <c>Idempotency-Key</c> header (IDEM-1).</summary>
    public static Task<HttpResponseMessage> PostKeyedAsync(this HttpClient client, string path, string json, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        return client.SendAsync(request);
    }
}
