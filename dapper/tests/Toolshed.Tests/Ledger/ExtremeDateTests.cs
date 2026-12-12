using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Ledger;

/// <summary>GEN-4: dates from 0001-01-01 are valid, and the date bounds of a statement still hold there.</summary>
public class ExtremeDateTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Fact]
    public async Task A_statement_for_the_first_day_includes_that_days_entries()
    {
        await app.StartAtAsync(new DateTime(1, 1, 1, 12, 0, 0, DateTimeKind.Utc));
        var member = await app.CreateMemberAsync();
        Assert.Equal(201, (int)(await app.Admin().PostAsJsonAsync($"/members/{member.Id}/payments", new { amountCents = 100 })).StatusCode);

        var statement = await (await app.Admin().GetAsync($"/members/{member.Id}/statement?from=0001-01-01&to=0001-01-01")).ReadJsonAsync();

        Assert.Equal(0, statement.GetProperty("openingBalanceCents").GetInt64());
        Assert.Equal(1, statement.GetProperty("entries").GetArrayLength());
        Assert.Equal(-100, statement.GetProperty("closingBalanceCents").GetInt64());
    }
}
