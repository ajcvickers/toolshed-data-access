using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Toolshed.Infrastructure.Errors;

namespace Toolshed.Tests.Unit;

public class ProblemMiddlewareTests
{
    [Fact]
    public async Task Kestrel_bad_request_is_a_400_validation_problem_not_a_500()
    {
        var middleware = new ProblemMiddleware(
            _ => throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge),
            NullLogger<ProblemMiddleware>.Instance);
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };

        await middleware.InvokeAsync(context);

        Assert.Equal(400, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        var problem = JsonDocument.Parse(context.Response.Body).RootElement;
        Assert.Equal(Problem.TypeBase + "validation", problem.GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Object, problem.GetProperty("errors").ValueKind);
    }
}
