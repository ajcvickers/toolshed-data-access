using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Tools;

namespace Toolshed.Tests.Foundations;

/// <summary>
/// GEN-8: a role check (step 4, 403 forbidden) comes before the suspension check (step 5, 403 member-suspended) on every
/// endpoint with a role limit. The callers below are suspended and also lack the role. Today is 2030-03-01.
/// </summary>
public class ForbiddenBeforeSuspendedTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;
    private TestMember _other = null!;
    private TestTool _tool = null!;
    private string _loanId = null!;
    private string _rentalFeeId = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
        _other = await app.CreateMemberAsync();
        _tool = await app.CreateToolAsync();
        _loanId = await app.WalkInAsync(_staff, (await app.CreateToolAsync(dailyFeeCents: 300)).Id, _member.Id, "2030-03-03");
        var statement = await (await app.Admin().GetAsync($"/members/{_member.Id}/statement?from=2030-03-01&to=2030-03-01")).ReadJsonAsync();
        _rentalFeeId = statement.GetProperty("entries")[0].GetProperty("id").GetString()!;
        await app.SetStatusAsync(_member.Id, "suspended");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> AsSuspendedMember(HttpMethod method, string path, string json = "{}", string? ifMatch = null) =>
        app.As(_member).SendJsonAsync(method, path, json, ifMatch);

    [Fact]
    public async Task Creating_a_member_as_suspended_staff()
    {
        await app.SetStatusAsync(_staff.Id, "suspended");

        var response = await app.As(_staff).PostAsJsonAsync("/members", new { email = "x@example.com", displayName = "X", role = "member" });

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Creating_a_tool() =>
        await (await AsSuspendedMember(HttpMethod.Post, "/tools")).ShouldBeProblemAsync(403, "forbidden");

    [Fact]
    public async Task Importing_tools() =>
        await (await AsSuspendedMember(HttpMethod.Post, "/tools/import", """{"tools":[]}""")).ShouldBeProblemAsync(403, "forbidden");

    [Fact]
    public async Task Patching_a_tool()
    {
        var response = await app.As(_member).PatchJsonAsync($"/tools/{_tool.Id}", """{"name":"X"}""", _tool.ETag);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Retiring_a_tool()
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/tools/{_tool.Id}");
        request.Headers.TryAddWithoutValidation("If-Match", _tool.ETag);

        await (await app.As(_member).SendAsync(request)).ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Reserving_for_another_member()
    {
        var json = JsonSerializer.Serialize(new { toolId = _tool.Id, startDate = "2030-03-02", endDate = "2030-03-03", memberId = _other.Id });

        await (await AsSuspendedMember(HttpMethod.Post, "/reservations", json)).ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Making_a_walk_in_loan()
    {
        var json = JsonSerializer.Serialize(new { toolId = _tool.Id, memberId = _member.Id, dueDate = "2030-03-03" });

        await (await AsSuspendedMember(HttpMethod.Post, "/loans", json)).ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task Returning_their_own_loan() =>
        await (await AsSuspendedMember(HttpMethod.Post, $"/loans/{_loanId}/return", """{"condition":"good"}"""))
            .ShouldBeProblemAsync(403, "forbidden");

    [Fact]
    public async Task Paying_for_themselves() =>
        await (await AsSuspendedMember(HttpMethod.Post, $"/members/{_member.Id}/payments", """{"amountCents":100}"""))
            .ShouldBeProblemAsync(403, "forbidden");

    [Fact]
    public async Task Waiving_their_own_entry() =>
        await (await AsSuspendedMember(HttpMethod.Post, $"/ledger-entries/{_rentalFeeId}/waive"))
            .ShouldBeProblemAsync(403, "forbidden");
}
