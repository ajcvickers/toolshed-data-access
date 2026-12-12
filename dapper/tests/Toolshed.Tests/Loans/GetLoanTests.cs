using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

/// <summary>LOAN-5. Today is 2030-03-01.</summary>
public class GetLoanTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;
    private TestTool _tool = null!;
    private string _loanId = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
        _tool = await app.CreateToolAsync();
        _loanId = await app.CheckOutAsync(_staff, await app.ReserveAsync(_member, _tool.Id, "2030-03-01", "2030-03-03"));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task The_owner_and_staff_get_a_loan()
    {
        foreach (var caller in new[] { _member, _staff })
        {
            var response = await app.As(caller).GetAsync($"/loans/{_loanId}");

            Assert.Equal(200, (int)response.StatusCode);
            Assert.Equal(_loanId, (await response.ReadJsonAsync()).GetProperty("id").GetString());
        }
    }

    [Fact]
    public async Task Another_member_gets_404()
    {
        var other = await app.CreateMemberAsync();

        var response = await app.As(other).GetAsync($"/loans/{_loanId}");

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("nope")]
    public async Task An_unknown_loan_is_404(string id)
    {
        var response = await app.As(_staff).GetAsync($"/loans/{id}");

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task The_embedded_tool_and_member_show_current_values()
    {
        await app.Admin().PatchJsonAsync($"/tools/{_tool.Id}", """{"name":"Renamed drill"}""", _tool.ETag);
        await app.Admin().PatchJsonAsync($"/members/{_member.Id}", """{"displayName":"Renamed member"}""",
            await app.ETagOfAsync(_member.Id));

        var loan = await (await app.As(_member).GetAsync($"/loans/{_loanId}")).ReadJsonAsync();

        Assert.Equal("Renamed drill", loan.GetProperty("tool").GetProperty("name").GetString());
        Assert.Equal("Renamed member", loan.GetProperty("member").GetProperty("displayName").GetString());
    }
}
