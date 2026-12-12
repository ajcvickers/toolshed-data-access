using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Operations;

/// <summary>One log line per request, audit lines for privileged changes, never an API key.</summary>
public class LoggingTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    private (WebApplicationFactory<Program> Host, CapturedLogs Logs) Logged()
    {
        var logs = new CapturedLogs();
        var host = app.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddLogging(l => l.AddProvider(logs))));
        return (host, logs);
    }

    private static HttpClient Client(WebApplicationFactory<Program> host, string key)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", key);
        return client;
    }

    [Fact]
    public async Task Each_request_is_logged_once_with_its_route_status_and_time()
    {
        var (host, logs) = Logged();
        await using var _ = host;

        await Client(host, ToolshedApp.AdminKey).GetAsync("/members/me");
        await Client(host, ToolshedApp.AdminKey).GetAsync("/members/no-such-member");

        var lines = logs.Entries.Where(e => e.Category == "Toolshed.Requests").Select(e => e.Message).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Single(lines, line => line.StartsWith("GET /members/me 200 ") && line.Contains(" ms ("));
        Assert.Single(lines, line => line.StartsWith("GET /members/{id} 404 "));
        Assert.DoesNotContain(logs.Entries, e => e.Category.StartsWith("Microsoft.AspNetCore.Hosting") && e.Level < LogLevel.Warning);
    }

    [Fact]
    public async Task Privileged_changes_are_audited_without_the_key()
    {
        var member = await app.CreateMemberAsync();
        var (host, logs) = Logged();
        await using var _ = host;
        var admin = Client(host, ToolshedApp.AdminKey);

        var rotated = await admin.PostAsync($"/members/{member.Id}/api-key", null);
        var newKey = (await rotated.ReadJsonAsync()).GetProperty("apiKey").GetString()!;
        await admin.PatchJsonAsync($"/members/{member.Id}", """{"role":"staff"}""", await app.ETagOfAsync(member.Id));
        await admin.SendJsonAsync(HttpMethod.Post, $"/members/{member.Id}/payments", """{"amountCents":100}""");

        var audit = logs.Entries.Where(e => e.Category == "Toolshed.Audit").Select(e => e.Message).ToList();
        Assert.Contains(audit, line => line.Contains("api-key rotated") && line.Contains(member.Id));
        Assert.Contains(audit, line => line.Contains("member changed") && line.Contains(member.Id) && line.Contains("role staff"));
        Assert.Contains(audit, line => line.Contains("payment") && line.Contains(member.Id) && line.Contains("100"));
        Assert.DoesNotContain(logs.Entries, e => e.Message.Contains(newKey) || e.Message.Contains(ToolshedApp.AdminKey));
    }

    [Fact]
    public async Task Nothing_is_audited_when_the_commit_fails()
    {
        // A deferred constraint trigger fails at COMMIT, after the handler has recorded the payment for the audit log.
        await using var connection = new Npgsql.NpgsqlConnection(Toolshed.Infrastructure.Database.DatabaseUrl.ToConnectionString(app.Database.Url));
        await connection.OpenAsync();
        await Dapper.SqlMapper.ExecuteAsync(connection, """
            create function fail_at_commit() returns trigger language plpgsql as $$
            begin if new.amount_cents = -4343 then raise exception 'injected commit failure'; end if; return null; end $$;
            create constraint trigger fail_at_commit after insert on ledger_entries deferrable initially deferred
                for each row execute function fail_at_commit();
            """);
        var member = await app.CreateMemberAsync();
        var (host, logs) = Logged();
        await using var _ = host;
        try
        {
            var response = await Client(host, ToolshedApp.AdminKey).SendJsonAsync(HttpMethod.Post, $"/members/{member.Id}/payments", """{"amountCents":4343}""");

            Assert.Equal(500, (int)response.StatusCode);
        }
        finally
        {
            await Dapper.SqlMapper.ExecuteAsync(connection, "drop trigger fail_at_commit on ledger_entries; drop function fail_at_commit();");
        }
        Assert.Equal(0, await app.BalanceOfAsync(member.Id));
        Assert.DoesNotContain(logs.Entries, e => e.Category == "Toolshed.Audit");
    }

    [Fact]
    public async Task A_patch_that_changes_nothing_is_not_audited()
    {
        var member = await app.CreateMemberAsync(displayName: "Same");
        var (host, logs) = Logged();
        await using var _ = host;

        var response = await Client(host, ToolshedApp.AdminKey).PatchJsonAsync($"/members/{member.Id}", """{"displayName":"Same"}""", member.ETag);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.DoesNotContain(logs.Entries, e => e.Category == "Toolshed.Audit");
    }

    [Fact]
    public void Test_hooks_are_announced_with_a_warning()
    {
        var (host, logs) = Logged();
        using var _ = host.CreateClient();

        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("TEST_HOOKS"));
    }
}
