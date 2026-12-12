using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Toolshed.Tests.Infrastructure;

/// <summary>
/// The server on real Kestrel over a loopback port, for behavior the in-process test server skips: request-target
/// normalization and Kestrel's own limits.
/// </summary>
public sealed class KestrelApp : ToolshedApp
{
    public Uri BaseAddress { get; private set; } = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        UseKestrel(0);
        StartServer();
        var address = Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        BaseAddress = new Uri(address);
    }

    /// <summary>A client of the Kestrel server (not the in-process test server).</summary>
    public HttpClient KestrelClient(string? apiKey = null)
    {
        var client = new HttpClient { BaseAddress = BaseAddress, Timeout = TimeSpan.FromSeconds(60) };
        if (apiKey is not null) client.DefaultRequestHeaders.Authorization = new("Bearer", apiKey);
        return client;
    }

    /// <summary>
    /// Sends <paramref name="method"/> <paramref name="target"/> byte for byte over HTTP/1.0, so the body is never chunked (HttpClient would remove dot segments), and
    /// returns the status code and body.
    /// </summary>
    public async Task<(int Status, string Body)> SendRawAsync(string method, string target, string? apiKey = AdminKey)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(BaseAddress.Host, BaseAddress.Port);
        await using var stream = tcp.GetStream();
        var request = new StringBuilder()
            .Append($"{method} {target} HTTP/1.0\r\nHost: {BaseAddress.Authority}\r\nConnection: close\r\n");
        if (apiKey is not null) request.Append($"Authorization: Bearer {apiKey}\r\n");
        if (method != "GET") request.Append("Content-Type: application/json\r\nContent-Length: 2\r\n\r\n{}");
        else request.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request.ToString()));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var response = await reader.ReadToEndAsync();
        var status = int.Parse(response.Split(' ', 3)[1]);
        var bodyStart = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return (status, bodyStart < 0 ? "" : response[(bodyStart + 4)..]);
    }
}
