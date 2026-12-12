using System.Net.Http.Json;
using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Members;
using Toolshed.Tests.Tools;

namespace Toolshed.Tests.Reservations;

/// <summary>RES-1..6. Today is 2030-03-01.</summary>
public class CreateReservationTests(ToolshedApp app) : IClassFixture<ToolshedApp>, IAsyncLifetime
{
    private TestMember _member = null!;
    private TestTool _tool = null!;

    public async Task InitializeAsync()
    {
        await app.StartAtAsync();
        _member = await app.CreateMemberAsync();
        _tool = await app.CreateToolAsync(dailyFeeCents: 300);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<HttpResponseMessage> PostAsync(string json, HttpClient? client = null) =>
        (client ?? app.As(_member)).SendJsonAsync(HttpMethod.Post, "/reservations", json);

    private string Body(string start = "2030-03-10", string end = "2030-03-13", string? toolId = null, string extra = "") =>
        $$"""{"toolId":"{{toolId ?? _tool.Id}}","startDate":"{{start}}","endDate":"{{end}}"{{extra}}}""";

    [Fact]
    public async Task A_member_reserves_a_tool_for_themselves()
    {
        var response = await PostAsync(Body());

        Assert.Equal(201, (int)response.StatusCode);
        var reservation = await response.ReadJsonAsync();
        var id = reservation.GetProperty("id").GetString()!;
        Assert.Equal($"/reservations/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal(_tool.Id, reservation.GetProperty("toolId").GetString());
        Assert.Equal(_member.Id, reservation.GetProperty("memberId").GetString());
        Assert.Equal("2030-03-10", reservation.GetProperty("startDate").GetString());
        Assert.Equal("2030-03-13", reservation.GetProperty("endDate").GetString());
        Assert.Equal(300, reservation.GetProperty("dailyFeeCents").GetInt64());
        Assert.Equal("reserved", reservation.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, reservation.GetProperty("loanId").ValueKind);
        Assert.StartsWith("2030-03-01T09:00:", reservation.GetProperty("createdAt").GetString());
    }

    [Fact]
    public async Task The_fee_is_fixed_when_the_reservation_is_made()
    {
        var id = (await (await PostAsync(Body())).ReadJsonAsync()).GetProperty("id").GetString();
        await app.Admin().PatchJsonAsync($"/tools/{_tool.Id}", """{"dailyFeeCents":999}""", _tool.ETag);

        var reservation = await (await app.As(_member).GetAsync($"/reservations/{id}")).ReadJsonAsync();

        Assert.Equal(300, reservation.GetProperty("dailyFeeCents").GetInt64());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("self")]
    public async Task A_null_or_own_member_id_books_for_the_caller(string memberId)
    {
        var json = memberId == "null" ? "null" : $"\"{_member.Id}\"";
        var response = await PostAsync(Body(extra: $",\"memberId\":{json}"));

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(_member.Id, (await response.ReadJsonAsync()).GetProperty("memberId").GetString());
    }

    [Fact]
    public async Task Staff_book_for_a_member()
    {
        var staff = await app.CreateMemberAsync("staff");

        var response = await PostAsync(Body(extra: $$""","memberId":"{{_member.Id}}" """), app.As(staff));

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(_member.Id, (await response.ReadJsonAsync()).GetProperty("memberId").GetString());
    }

    [Theory]
    [InlineData("\"{other}\"")]
    [InlineData("\"nope\"")]
    [InlineData("5")]
    [InlineData("\"\"")]
    public async Task A_member_booking_for_anyone_else_is_forbidden_before_validation(string memberIdJson)
    {
        var other = await app.CreateMemberAsync();

        var response = await PostAsync($$"""{"memberId":{{memberIdJson.Replace("{other}", other.Id)}}}""");

        await response.ShouldBeProblemAsync(403, "forbidden");
    }

    [Fact]
    public async Task A_suspended_caller_is_stopped_before_validation()
    {
        await app.SetStatusAsync(_member.Id, "suspended");

        await (await PostAsync("{}")).ShouldBeProblemAsync(403, "member-suspended");
    }

    [Theory]
    [InlineData("{}", "endDate,startDate,toolId")]
    [InlineData("""{"toolId":null,"startDate":null,"endDate":null}""", "endDate,startDate,toolId")]
    [InlineData("""{"toolId":5,"startDate":"2030-03-10","endDate":"2030-03-11"}""", "toolId")]
    [InlineData("""{"toolId":"nope","startDate":"2030-03-10","endDate":"2030-03-11"}""", "toolId")]
    [InlineData("""{"toolId":"{tool}","startDate":"2030-02-28","endDate":"2030-03-02"}""", "startDate")]
    [InlineData("""{"toolId":"{tool}","startDate":"2030-05-01","endDate":"2030-05-02"}""", "startDate")]
    [InlineData("""{"toolId":"{tool}","startDate":"2030-03-10","endDate":"2030-03-10"}""", "endDate")]
    [InlineData("""{"toolId":"{tool}","startDate":"2030-03-10","endDate":"2030-03-09"}""", "endDate")]
    [InlineData("""{"toolId":"{tool}","startDate":"2030-03-10","endDate":"2030-03-25"}""", "endDate")]
    [InlineData("""{"toolId":"{tool}","startDate":"2030-02-30","endDate":"2030-03-25"}""", "startDate")]
    [InlineData("""{"toolId":"{tool}","startDate":"2030-03-10","endDate":"03/11/2030"}""", "endDate")]
    [InlineData("""{"toolId":"{tool}","startDate":20300310,"endDate":"2030-03-11"}""", "startDate")]
    [InlineData("""{"toolId":"nope","startDate":"2030-02-01","endDate":"2030-02-01"}""", "endDate,startDate,toolId")]
    public async Task Invalid_input_is_keyed_exactly(string json, string keys)
    {
        var response = await PostAsync(json.Replace("{tool}", _tool.Id));

        await CreateMemberTests.AssertValidationKeysAsync(response, keys.Split(','));
    }

    [Fact]
    public async Task Staff_naming_an_unknown_member_is_a_validation_error()
    {
        var staff = await app.CreateMemberAsync("staff");

        var response = await PostAsync(Body(extra: ""","memberId":"nope" """), app.As(staff));

        await CreateMemberTests.AssertValidationKeysAsync(response, ["memberId"]);
    }

    [Theory]
    [InlineData("2030-03-01", "2030-03-02")]
    [InlineData("2030-04-30", "2030-05-14")]
    public async Task The_booking_window_is_inclusive(string start, string end)
    {
        Assert.Equal(201, (int)(await PostAsync(Body(start, end))).StatusCode);
    }

    [Fact]
    public async Task A_retired_tool_is_unavailable()
    {
        await PatchToolTests.RetireAsync(app, _tool);

        await (await PostAsync(Body())).ShouldBeProblemAsync(409, "tool-unavailable");
    }

    [Fact]
    public async Task A_broken_tool_is_unavailable_even_for_a_suspended_member()
    {
        var broken = await app.CreateToolAsync(condition: "broken");
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(_member.Id, "suspended");

        var response = await PostAsync(Body(toolId: broken.Id, extra: $$""","memberId":"{{_member.Id}}" """), app.As(staff));

        await response.ShouldBeProblemAsync(409, "tool-unavailable");
    }

    [Fact]
    public async Task Booking_for_a_suspended_member_is_forbidden_by_the_business_rule()
    {
        var staff = await app.CreateMemberAsync("staff");
        await app.SetStatusAsync(_member.Id, "suspended");

        var response = await PostAsync(Body(extra: $$""","memberId":"{{_member.Id}}" """), app.As(staff));

        await response.ShouldBeProblemAsync(403, "member-suspended");
    }

    [Fact]
    public async Task A_fourth_active_reservation_exceeds_the_limit()
    {
        for (var i = 0; i < 3; i++)
        {
            var tool = await app.CreateToolAsync();
            await app.ReserveAsync(_member, tool.Id, "2030-03-10", "2030-03-11");
        }

        await (await PostAsync(Body())).ShouldBeProblemAsync(409, "active-limit-exceeded");
    }

    [Theory]
    [InlineData("2030-03-10", "2030-03-13")]
    [InlineData("2030-03-12", "2030-03-14")]
    [InlineData("2030-03-08", "2030-03-11")]
    [InlineData("2030-03-11", "2030-03-12")]
    [InlineData("2030-03-05", "2030-03-19")]
    public async Task Overlapping_an_existing_reservation_conflicts(string start, string end)
    {
        var other = await app.CreateMemberAsync();
        await app.ReserveAsync(other, _tool.Id, "2030-03-10", "2030-03-13");

        await (await PostAsync(Body(start, end))).ShouldBeProblemAsync(409, "reservation-conflict");
    }

    [Theory]
    [InlineData("2030-03-13", "2030-03-15")]
    [InlineData("2030-03-08", "2030-03-10")]
    public async Task Adjacent_ranges_do_not_conflict(string start, string end)
    {
        var other = await app.CreateMemberAsync();
        await app.ReserveAsync(other, _tool.Id, "2030-03-10", "2030-03-13");

        Assert.Equal(201, (int)(await PostAsync(Body(start, end))).StatusCode);
    }

    [Fact]
    public async Task Unknown_properties_are_ignored()
    {
        var response = await app.As(_member).PostAsJsonAsync("/reservations",
            new { toolId = _tool.Id, startDate = "2030-03-10", endDate = "2030-03-11", status = "cancelled", dailyFeeCents = 1 });

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal("reserved", (await response.ReadJsonAsync()).GetProperty("status").GetString());
    }
}
