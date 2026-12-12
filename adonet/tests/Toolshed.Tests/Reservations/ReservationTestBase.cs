using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Reservations;

/// <summary>Reservation tests start on 2030-03-01 10:00 UTC; dates below are relative to that "today".</summary>
public abstract class ReservationTestBase(ApiFixture fixture) : ApiTestBase(fixture)
{
    protected static readonly DateOnly Today = new(2030, 3, 1);

    protected static string Day(int offset) => Today.AddDays(offset).ToString("yyyy-MM-dd");

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await StartAtAsync("2030-03-01T10:00:00Z");
    }

    protected async Task<string> ToolAsync(object? overrides = null) => ApiClient.Id(await Api.CreateToolAsync(overrides));

    protected Task MoveClockAsync(string iso) =>
        Api.SetClockAsync(DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture));

    protected async Task<long> BalanceAsync(string memberId) =>
        (await Api.GetJsonAsync($"/members/{memberId}")).GetProperty("balanceCents").GetInt64();

    /// <summary>
    /// A member's ledger entries, read as a client would: the statement for the half-year either side of today. It
    /// checks that the window holds all of them (nothing before it, and the closing balance is the balance).
    /// </summary>
    protected async Task<List<JsonElement>> EntriesAsync(string memberId)
    {
        var statement = await Api.GetJsonAsync($"/members/{memberId}/statement?from={Day(-180)}&to={Day(180)}");
        Assert.Equal(0, statement.GetProperty("openingBalanceCents").GetInt64());
        Assert.Equal(await BalanceAsync(memberId), statement.GetProperty("closingBalanceCents").GetInt64());
        return statement.GetProperty("entries").EnumerateArray().ToList();
    }

    /// <summary>The id of a member's only ledger entry of one type.</summary>
    protected async Task<string> EntryIdAsync(string memberId, string type) =>
        ApiClient.Id(Assert.Single(await EntriesAsync(memberId, type)));

    protected static string? Str(JsonElement e, string name) =>
        e.GetProperty(name).ValueKind == JsonValueKind.Null ? null : e.GetProperty(name).GetString();

    /// <summary>A member's ledger entries of one type.</summary>
    protected async Task<List<JsonElement>> EntriesAsync(string memberId, string type) =>
        (await EntriesAsync(memberId)).Where(e => e.GetProperty("type").GetString() == type).ToList();

    /// <summary>Every item of a list endpoint, following nextCursor (each item once, and a bounded number of pages).</summary>
    protected async Task<List<JsonElement>> AllAsync(string path, string key = ApiClient.AdminKey)
    {
        var items = new List<JsonElement>();
        string? cursor = null;
        var pages = 0;
        do
        {
            if (++pages > 100) Assert.Fail($"{path} still has a nextCursor after 100 pages.");
            var separator = path.Contains('?') ? '&' : '?';
            var page = await Api.GetJsonAsync($"{path}{separator}limit=100" + (cursor is null ? "" : $"&cursor={cursor}"), key);
            items.AddRange(page.GetProperty("items").EnumerateArray());
            cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetString();
            if (cursor is not null) Assert.Equal(100, page.GetProperty("items").GetArrayLength()); // PAGE-1, v0.10 C-13
        }
        while (cursor is not null);
        Assert.Equal(items.Count, items.Select(i => i.GetProperty("id").GetString()).Distinct().Count());
        return items;
    }
}
