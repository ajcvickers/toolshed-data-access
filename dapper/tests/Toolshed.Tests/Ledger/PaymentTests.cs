using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Ledger;

/// <summary>LED-4. Today is 2030-03-01.</summary>
public class PaymentTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> PayAsync(string json, TestMember? caller = null, string? memberId = null) =>
        app.As(caller ?? _staff).SendJsonAsync(HttpMethod.Post, $"/members/{memberId ?? _member.Id}/payments", json);

    [Fact]
    public async Task Staff_record_a_payment()
    {
        var response = await PayAsync("""{"amountCents":2500}""");

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Null(response.Headers.Location);
        var entry = await response.ReadJsonAsync();
        Assert.Equal(32, entry.GetProperty("id").GetString()!.Length);
        Assert.Equal(_member.Id, entry.GetProperty("memberId").GetString());
        Assert.Equal("payment", entry.GetProperty("type").GetString());
        Assert.Equal(-2500, entry.GetProperty("amountCents").GetInt64());
        Assert.StartsWith("2030-03-01T09:00:", entry.GetProperty("postedAt").GetString());
        Assert.EndsWith("Z", entry.GetProperty("postedAt").GetString());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("loanId").ValueKind);
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("reservationId").ValueKind);
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("waivesEntryId").ValueKind);
    }

    [Fact]
    public async Task A_payment_lowers_the_balance_below_zero()
    {
        await PayAsync("""{"amountCents":2500}""");

        Assert.Equal(-2500, await app.BalanceOfAsync(_member.Id));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("10000000")]
    [InlineData("300.0")]
    public async Task Amounts_from_1_to_10000000_are_accepted(string amount)
    {
        var response = await PayAsync($$"""{"amountCents":{{amount}}}""");

        Assert.Equal(201, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("""{"amountCents":0}""")]
    [InlineData("""{"amountCents":-5}""")]
    [InlineData("""{"amountCents":10000001}""")]
    [InlineData("""{"amountCents":1e300}""")]
    [InlineData("""{"amountCents":2.5}""")]
    [InlineData("""{"amountCents":"5"}""")]
    [InlineData("""{"amountCents":null}""")]
    [InlineData("{}")]
    public async Task Other_amounts_are_validation_errors(string json)
    {
        var response = await PayAsync(json);

        await CreateMemberTests.AssertValidationKeysAsync(response, ["amountCents"]);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("")]
    public async Task A_body_that_is_not_an_object_is_a_validation_error(string json)
    {
        var response = await PayAsync(json);

        await response.ShouldBeProblemAsync(400, "validation");
    }

    [Fact]
    public async Task A_member_paying_for_themselves_is_forbidden()
    {
        var response = await PayAsync("{}", _member);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task A_member_naming_another_member_gets_404()
    {
        var other = await app.CreateMemberAsync();

        var response = await PayAsync("{}", _member, other.Id);

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task An_unknown_member_is_404()
    {
        var response = await PayAsync("""{"amountCents":5}""", memberId: "0123456789abcdef0123456789abcdef");

        await response.ShouldBeProblemAsync(404, "not-found");
    }

    [Fact]
    public async Task A_suspended_staff_member_cannot_record_payments()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(staff.Id, "suspended");

        var response = await PayAsync("{}", staff);

        await response.ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task A_suspended_member_can_still_be_paid_for()
    {
        await app.SetStatusAsync(_member.Id, "suspended");

        var response = await PayAsync("""{"amountCents":5}""");

        Assert.Equal(201, (int)response.StatusCode);
    }
}
