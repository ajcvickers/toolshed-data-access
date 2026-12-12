using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Unit;

/// <summary>
/// Kestrel rejects a body over its size limit by throwing from the body stream. Only a real Kestrel server enforces
/// the limit (scripts/local-smoke.sh checks it end to end); this checks how the error is answered.
/// </summary>
public class ProblemMiddlewareTests
{
    private static async Task<(int Status, JsonElement Body)> InvokeAsync(RequestDelegate next)
    {
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await new ProblemMiddleware(next, NullLogger<ProblemMiddleware>.Instance).InvokeAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, JsonDocument.Parse(context.Response.Body).RootElement.Clone());
    }

    [Fact]
    public async Task A_body_over_the_size_limit_is_a_413_problem()
    {
        var (status, body) = await InvokeAsync(_ => throw new BadHttpRequestException("Request body too large.", 413));

        Assert.Equal(413, status);
        Assert.Equal(ProblemTypes.Uri(ProblemTypes.PayloadTooLarge), body.GetProperty("type").GetString());
        Assert.Equal(413, body.GetProperty("status").GetInt32());
    }

    [Theory]
    [InlineData(400)] // for example bad chunk framing
    [InlineData(408)] // the request body timed out
    public async Task A_body_that_cannot_be_read_is_a_validation_problem_like_invalid_JSON(int kestrelStatus)
    {
        var (status, body) = await InvokeAsync(_ => throw new BadHttpRequestException("Unreadable body.", kestrelStatus));

        Assert.Equal(400, status);
        Assert.Equal(ProblemTypes.Uri(ProblemTypes.Validation), body.GetProperty("type").GetString());
        Assert.Empty(body.GetProperty("errors").EnumerateObject());
    }
}
