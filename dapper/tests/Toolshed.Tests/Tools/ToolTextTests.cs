using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Tools;

/// <summary>GEN-10 string rules on tools (TOOL-2, TOOL-7) with non-ASCII text, and the createdAt sorts.</summary>
public class ToolTextTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    public async Task InitializeAsync() => await app.StartAtAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<List<string>> NamesAsync(string query) =>
        (await (await app.Admin().GetAsync("/tools" + query)).ReadJsonAsync()).GetProperty("items").EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()!).ToList();

    [Fact]
    public async Task The_name_sort_compares_lowered_names_by_code_point()
    {
        // A locale collation would put "ab" before "a-c" (ignoring the hyphen) and "Éclair" next to "e".
        foreach (var name in new[] { "zebra", "Éclair", "ab", "a-c", "eel" })
        {
            await app.CreateToolAsync(name: name);
        }

        Assert.Equal(["a-c", "ab", "eel", "zebra", "Éclair"], await NamesAsync("?sort=name"));
        Assert.Equal(["Éclair", "zebra", "eel", "ab", "a-c"], await NamesAsync("?sort=-name"));
    }

    [Fact]
    public async Task Q_matches_non_ascii_letters_case_insensitively()
    {
        await app.CreateToolAsync(name: "ÉCLAIR ΩMEGA");
        await app.CreateToolAsync(name: "Plain", description: "Ärger");

        Assert.Equal(["ÉCLAIR ΩMEGA"], await NamesAsync("?q=" + Uri.EscapeDataString("éclair ω")));
        Assert.Equal(["Plain"], await NamesAsync("?q=" + Uri.EscapeDataString("äRGER")));
    }

    [Fact]
    public async Task CreatedAt_sorts_run_in_both_directions()
    {
        foreach (var hour in new[] { 10, 11, 12 })
        {
            await app.SetClockAsync(new DateTime(2030, 3, 1, hour, 0, 0, DateTimeKind.Utc));
            await app.CreateToolAsync(name: $"made at {hour}");
        }

        Assert.Equal(["made at 10", "made at 11", "made at 12"], await NamesAsync("?sort=createdAt"));
        Assert.Equal(["made at 12", "made at 11", "made at 10"], await NamesAsync("?sort=-createdAt"));
    }

    [Fact]
    public async Task Description_length_counts_code_points()
    {
        // Each emoji is one code point but two UTF-16 units.
        var create = (string description) => app.Admin().PostAsJsonAsync("/tools", new
        {
            assetTag = TestTools.NewAssetTag(), name = "Long", category = "other", dailyFeeCents = 0, depositCents = 0, description,
        });

        Assert.Equal(201, (int)(await create(string.Concat(Enumerable.Repeat("😀", 2000)))).StatusCode);
        var tooLong = await create(string.Concat(Enumerable.Repeat("😀", 2001)));
        var problem = await tooLong.ShouldBeProblemAsync(400, "validation");
        Assert.True(problem.GetProperty("errors").TryGetProperty("description", out _));
    }

    [Fact]
    public async Task Names_are_trimmed_of_unicode_white_space()
    {
        var response = await app.Admin().PostAsJsonAsync("/tools", new
        {
            assetTag = TestTools.NewAssetTag(), name = "  Drill　\n", category = "other", dailyFeeCents = 0, depositCents = 0,
        });

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal("Drill", (await response.ReadJsonAsync()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_name_of_only_unicode_white_space_is_invalid()
    {
        var response = await app.Admin().PostAsJsonAsync("/tools", new
        {
            assetTag = TestTools.NewAssetTag(), name = "  ", category = "other", dailyFeeCents = 0, depositCents = 0,
        });

        var problem = await response.ShouldBeProblemAsync(400, "validation");
        Assert.True(problem.GetProperty("errors").TryGetProperty("name", out _));
    }
}
