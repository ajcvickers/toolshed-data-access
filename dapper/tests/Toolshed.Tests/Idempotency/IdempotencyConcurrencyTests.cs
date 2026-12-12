using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Idempotency;

/// <summary>IDEM-3 and IDEM-4 under bursts. Today is 2030-03-01.</summary>
public class IdempotencyConcurrencyTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task A_burst_of_identical_keyed_checkouts_lends_the_tool_once()
    {
        var member = await app.CreateMemberAsync();
        var tool = await app.CreateToolAsync(dailyFeeCents: 300);
        var json = $$"""{"toolId":"{{tool.Id}}","memberId":"{{member.Id}}","dueDate":"2030-03-03"}""";
        var client = app.As(_staff);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => client.PostKeyedAsync("/loans", json, "burst")));

        var created = responses.Where(r => (int)r.StatusCode == 201).ToList();
        Assert.NotEmpty(created);
        var bodies = await Task.WhenAll(created.Select(r => r.Content.ReadAsStringAsync()));
        Assert.Single(bodies.Distinct());
        foreach (var response in responses.Where(r => (int)r.StatusCode != 201))
        {
            await response.ShouldBeProblemAsync(409, "idempotency-key-in-progress");
        }
        var loans = await (await app.Admin().GetAsync($"/loans?toolId={tool.Id}")).ReadJsonAsync();
        Assert.Equal(1, loans.GetProperty("items").GetArrayLength());
        Assert.Equal(600, await app.BalanceOfAsync(member.Id));
    }

    [Fact]
    public async Task A_burst_of_different_bodies_under_one_key_has_one_winner()
    {
        var member = await app.CreateMemberAsync();
        var client = app.As(_staff);

        var responses = await Task.WhenAll(Enumerable.Range(1, 10).Select(i =>
            client.PostKeyedAsync($"/members/{member.Id}/payments", $$"""{"amountCents":{{i}}}""", "burst-pay")));

        var winner = Assert.Single(responses, r => (int)r.StatusCode == 201);
        foreach (var response in responses.Where(r => r != winner))
        {
            await response.ShouldBeProblemAsync(422, "idempotency-key-reuse");
        }
        var amount = (await winner.ReadJsonAsync()).GetProperty("amountCents").GetInt64();
        Assert.Equal(amount, await app.BalanceOfAsync(member.Id));
    }
}
