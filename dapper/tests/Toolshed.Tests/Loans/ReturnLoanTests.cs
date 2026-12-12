using System.Net.Http.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Loans;

/// <summary>LOAN-4. Today is 2030-03-01; the loan is due 2030-03-04.</summary>
public class ReturnLoanTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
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
        _tool = await app.CreateToolAsync(dailyFeeCents: 300, condition: "good");
        _loanId = await app.WalkInAsync(_staff, _tool.Id, _member.Id, "2030-03-04");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> ReturnAsync(string json = """{"condition":"good"}""", TestMember? caller = null, string? loanId = null) =>
        app.As(caller ?? _staff).SendJsonAsync(HttpMethod.Post, $"/loans/{loanId ?? _loanId}/return", json);

    private static Task SetDateAsync(ToolshedApp app, int day) =>
        app.SetClockAsync(new DateTime(2030, 3, day, 15, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task Returning_on_time_releases_the_deposit_and_charges_nothing_more()
    {
        await SetDateAsync(app, 4);

        var response = await ReturnAsync("""{"condition":"worn"}""");

        Assert.Equal(200, (int)response.StatusCode);
        var loan = await response.ReadJsonAsync();
        Assert.Equal(_loanId, loan.GetProperty("id").GetString());
        Assert.Equal("returned", loan.GetProperty("status").GetString());
        Assert.Equal("2030-03-04", loan.GetProperty("returnedDate").GetString());
        Assert.Equal("worn", loan.GetProperty("returnCondition").GetString());
        Assert.Equal("released", loan.GetProperty("depositStatus").GetString());
        Assert.Equal(900, await app.BalanceOfAsync(_member.Id));
        var tool = await (await app.Admin().GetAsync($"/tools/{_tool.Id}")).ReadJsonAsync();
        Assert.Equal("worn", tool.GetProperty("condition").GetString());
    }

    [Fact]
    public async Task Returning_early_charges_nothing_more()
    {
        var response = await ReturnAsync();

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("2030-03-01", (await response.ReadJsonAsync()).GetProperty("returnedDate").GetString());
        Assert.Equal(900, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_broken_return_forfeits_the_deposit_and_changes_the_tool_etag()
    {
        var response = await ReturnAsync("""{"condition":"broken"}""");

        Assert.Equal("forfeited", (await response.ReadJsonAsync()).GetProperty("depositStatus").GetString());
        var tool = await app.Admin().GetAsync($"/tools/{_tool.Id}");
        Assert.Equal("broken", (await tool.ReadJsonAsync()).GetProperty("condition").GetString());
        Assert.NotEqual(_tool.ETag, tool.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task The_same_condition_keeps_the_tool_etag()
    {
        await ReturnAsync();

        var tool = await app.Admin().GetAsync($"/tools/{_tool.Id}");
        Assert.Equal(_tool.ETag, tool.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task A_late_return_posts_twice_the_daily_fee_per_day_late()
    {
        await SetDateAsync(app, 7);

        var response = await ReturnAsync();

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(900 + 2 * 300 * 3, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_late_return_of_a_free_tool_posts_nothing()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 0);
        var loanId = await app.WalkInAsync(_staff, tool.Id, _member.Id, "2030-03-02");
        await SetDateAsync(app, 9);

        var response = await ReturnAsync(loanId: loanId);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(900, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_returned_loan_cannot_be_returned_again()
    {
        await ReturnAsync();

        var response = await ReturnAsync();

        await response.ShouldBeProblemAsync(409, "invalid-state");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"condition":null}""")]
    [InlineData("""{"condition":"Good"}""")]
    [InlineData("""{"condition":5}""")]
    public async Task The_condition_is_required_and_must_be_a_tool_condition(string json)
    {
        var response = await ReturnAsync(json);

        await CreateMemberTests.AssertValidationKeysAsync(response, ["condition"]);
    }

    [Fact]
    public async Task A_body_that_is_not_an_object_is_a_validation_error()
    {
        var response = await ReturnAsync("[1]");

        await response.ShouldBeProblemAsync(400, "validation");
    }

    [Fact]
    public async Task A_member_returning_their_own_loan_is_forbidden()
    {
        var response = await ReturnAsync("{}", _member);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task A_member_returning_another_members_loan_gets_404()
    {
        var other = await app.CreateMemberAsync();

        var response = await ReturnAsync("{}", other);

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task An_unknown_loan_is_404()
    {
        var response = await ReturnAsync("{}", loanId: "0123456789abcdef0123456789abcdef");

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task A_suspended_staff_member_cannot_return()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(staff.Id, "suspended");

        var response = await ReturnAsync("{}", staff);

        await response.ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task A_returned_tool_can_be_lent_again()
    {
        await ReturnAsync();
        var other = await app.CreateMemberAsync();

        var response = await app.As(_staff).PostAsJsonAsync("/loans", new { toolId = _tool.Id, memberId = other.Id, dueDate = "2030-03-03" });

        Assert.Equal(201, (int)response.StatusCode);
    }

    [Fact]
    public async Task Validation_comes_before_invalid_state()
    {
        Assert.Equal(200, (int)(await ReturnAsync()).StatusCode);

        var again = await ReturnAsync("""{"condition":"shiny"}""");

        var problem = await again.ShouldBeProblemAsync(400, "validation");
        Assert.True(problem.GetProperty("errors").TryGetProperty("condition", out _));
    }
}
