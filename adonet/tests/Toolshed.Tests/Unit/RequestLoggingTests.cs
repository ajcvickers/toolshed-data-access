using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Toolshed.Api.Infrastructure;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Unit;

/// <summary>The request log line records what the client actually got, also when the request failed.</summary>
public class RequestLoggingTests
{
    private static async Task<string> LoggedLineAsync(RequestDelegate next, bool abort = false)
    {
        var log = new ServerLog();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(log));
        var context = new DefaultHttpContext { Request = { Method = "GET", Path = "/tools" } };
        if (abort)
        {
            using var aborted = new CancellationTokenSource();
            await aborted.CancelAsync();
            context.RequestAborted = aborted.Token;
        }

        await Assert.ThrowsAnyAsync<Exception>(() =>
            new RequestLogging(next, factory.CreateLogger<RequestLogging>()).InvokeAsync(context));
        return Assert.Single(log.Entries).Message;
    }

    [Fact]
    public async Task An_exception_that_escapes_is_logged_as_500_not_200() =>
        Assert.StartsWith("GET /tools 500 ", await LoggedLineAsync(_ => throw new InvalidOperationException()));

    [Fact]
    public async Task A_request_the_client_abandoned_is_logged_as_aborted() =>
        Assert.StartsWith("GET /tools aborted ",
            await LoggedLineAsync(_ => throw new OperationCanceledException(), abort: true));
}
