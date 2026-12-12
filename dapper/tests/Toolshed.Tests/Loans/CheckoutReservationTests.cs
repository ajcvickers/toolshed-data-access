using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;

namespace Toolshed.Tests.Loans;

/// <summary>LOAN-1 (reservation form) and LOAN-2. Today is 2030-03-01.</summary>
public class CheckoutReservationTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _staff = null!;
    private TestMember _member = null!;
    private TestTool _tool = null!;
    private string _reservationId = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _staff = await app.CreateMemberAsync("staff");
        _member = await app.CreateMemberAsync(displayName: "Pat");
        _tool = await app.CreateToolAsync(name: "Cordless drill 18V", dailyFeeCents: 300, depositCents: 5000);
        _reservationId = await app.ReserveAsync(_member, _tool.Id, "2030-03-01", "2030-03-04");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> PostAsync(string json, TestMember? caller = null) =>
        app.As(caller ?? _staff).SendJsonAsync(HttpMethod.Post, "/loans", json);

    [Fact]
    public async Task Staff_check_out_a_reservation_on_its_start_date()
    {
        var response = await PostAsync($$"""{"reservationId":"{{_reservationId}}"}""");

        Assert.Equal(201, (int)response.StatusCode);
        var loan = await response.ReadJsonAsync();
        var id = loan.GetProperty("id").GetString()!;
        Assert.Equal($"/loans/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(_tool.Id, loan.GetProperty("tool").GetProperty("id").GetString());
        Assert.Equal(_tool.AssetTag, loan.GetProperty("tool").GetProperty("assetTag").GetString());
        Assert.Equal("Cordless drill 18V", loan.GetProperty("tool").GetProperty("name").GetString());
        Assert.Equal(_member.Id, loan.GetProperty("member").GetProperty("id").GetString());
        Assert.Equal("Pat", loan.GetProperty("member").GetProperty("displayName").GetString());
        Assert.Equal(_reservationId, loan.GetProperty("reservationId").GetString());
        Assert.Equal("2030-03-01", loan.GetProperty("checkoutDate").GetString());
        Assert.Equal("2030-03-04", loan.GetProperty("dueDate").GetString());
        Assert.Equal(JsonValueKind.Null, loan.GetProperty("returnedDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, loan.GetProperty("returnCondition").ValueKind);
        Assert.Equal(300, loan.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal(5000, loan.GetProperty("depositCents").GetInt64());
        Assert.Equal("held", loan.GetProperty("depositStatus").GetString());
        Assert.Equal("active", loan.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Checkout_marks_the_reservation_and_posts_the_rental_fee()
    {
        var loanId = await app.CheckOutAsync(_staff, _reservationId);

        var reservation = await (await app.As(_member).GetAsync($"/reservations/{_reservationId}")).ReadJsonAsync();
        Assert.Equal("checked-out", reservation.GetProperty("status").GetString());
        Assert.Equal(loanId, reservation.GetProperty("loanId").GetString());
        Assert.Equal(900, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task A_zero_fee_checkout_posts_no_charge()
    {
        var tool = await app.CreateToolAsync(dailyFeeCents: 0);
        var member = await app.CreateMemberAsync();
        var reservationId = await app.ReserveAsync(member, tool.Id, "2030-03-01", "2030-03-03");

        await app.CheckOutAsync(_staff, reservationId);

        Assert.Equal(0, await app.BalanceOfAsync(member.Id));
    }

    [Fact]
    public async Task The_fee_is_the_one_fixed_when_reserving()
    {
        await app.Admin().PatchJsonAsync($"/tools/{_tool.Id}", """{"dailyFeeCents":1000,"depositCents":7000}""", _tool.ETag);

        var loan = await (await PostAsync($$"""{"reservationId":"{{_reservationId}}"}""")).ReadJsonAsync();

        Assert.Equal(300, loan.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal(7000, loan.GetProperty("depositCents").GetInt64()); // copied from the tool at checkout
        Assert.Equal(900, await app.BalanceOfAsync(_member.Id));
    }

    [Fact]
    public async Task Walk_in_properties_are_ignored_in_the_reservation_form()
    {
        var response = await PostAsync($$"""{"reservationId":"{{_reservationId}}","toolId":5,"memberId":"nope","dueDate":"x"}""");

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal("2030-03-04", (await response.ReadJsonAsync()).GetProperty("dueDate").GetString());
    }

    [Fact]
    public async Task A_member_cannot_check_out()
    {
        var response = await PostAsync($$"""{"reservationId":"{{_reservationId}}"}""", _member);

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task A_suspended_staff_member_cannot_check_out()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(staff.Id, "suspended");

        var response = await PostAsync("""{"reservationId":5}""", staff);

        await response.ShouldBeProblemAsync(403, "member-suspended");
    }

    [Theory]
    [InlineData("5")]
    [InlineData("\"\"")]
    [InlineData("\"0123456789abcdef0123456789abcdef\"")]
    [InlineData("true")]
    public async Task A_bad_or_unknown_reservation_id_is_a_validation_error(string reservationId)
    {
        var response = await PostAsync($$"""{"reservationId":{{reservationId}}}""");

        await CreateMemberTests.AssertValidationKeysAsync(response, ["reservationId"]);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("{")]
    public async Task A_body_that_is_not_an_object_is_a_validation_error(string json)
    {
        var response = await PostAsync(json);

        await response.ShouldBeProblemAsync(400, "validation");
    }

    [Fact]
    public async Task A_reservation_cannot_be_checked_out_before_its_start_date()
    {
        var reservationId = await app.ReserveAsync(_member, _tool.Id, "2030-03-05", "2030-03-07");

        var response = await PostAsync($$"""{"reservationId":"{{reservationId}}"}""");

        await response.ShouldBeProblemAsync(409, "invalid-state");
    }

    [Fact]
    public async Task A_cancelled_reservation_cannot_be_checked_out()
    {
        await app.As(_staff).PostAsync($"/reservations/{_reservationId}/cancel", null);

        var response = await PostAsync($$"""{"reservationId":"{{_reservationId}}"}""");

        await response.ShouldBeProblemAsync(409, "invalid-state");
    }

    [Fact]
    public async Task A_reservation_cannot_be_checked_out_twice()
    {
        await app.CheckOutAsync(_staff, _reservationId);

        var response = await PostAsync($$"""{"reservationId":"{{_reservationId}}"}""");

        await response.ShouldBeProblemAsync(409, "invalid-state");
    }

    [Fact]
    public async Task An_expired_reservation_cannot_be_checked_out()
    {
        await app.SetClockAsync(TestReservations.Now.AddDays(1));

        var response = await PostAsync($$"""{"reservationId":"{{_reservationId}}"}""");

        await response.ShouldBeProblemAsync(409, "invalid-state");
    }

    [Fact]
    public async Task A_broken_tool_cannot_be_checked_out()
    {
        await app.Admin().PatchJsonAsync($"/tools/{_tool.Id}", """{"condition":"broken"}""", _tool.ETag);

        var response = await PostAsync($$"""{"reservationId":"{{_reservationId}}"}""");

        await response.ShouldBeProblemAsync(409, "tool-unavailable");
    }

    [Fact]
    public async Task The_state_rule_comes_before_the_tool_rule()
    {
        var reservationId = await app.ReserveAsync(_member, _tool.Id, "2030-03-05", "2030-03-07");
        await app.Admin().PatchJsonAsync($"/tools/{_tool.Id}", """{"condition":"broken"}""", _tool.ETag);

        var response = await PostAsync($$"""{"reservationId":"{{reservationId}}"}""");

        await response.ShouldBeProblemAsync(409, "invalid-state");
    }
}
