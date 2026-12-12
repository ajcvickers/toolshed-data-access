using System.Net.Http.Json;

namespace Toolshed.Tests.Infrastructure;

public static class TestLoans
{
    /// <summary>Checks out <paramref name="reservationId"/> as <paramref name="staff"/> (LOAN-1) and returns the loan id.</summary>
    public static async Task<string> CheckOutAsync(this ToolshedApp app, TestMember staff, string reservationId)
    {
        var response = await app.As(staff).PostAsJsonAsync("/loans", new { reservationId });
        Assert.True(201 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.ReadJsonAsync()).GetProperty("id").GetString()!;
    }

    /// <summary>Lends <paramref name="toolId"/> to <paramref name="memberId"/> without a reservation (LOAN-1) and returns the loan id.</summary>
    public static async Task<string> WalkInAsync(this ToolshedApp app, TestMember staff, string toolId, string memberId, string dueDate)
    {
        var response = await app.As(staff).PostAsJsonAsync("/loans", new { toolId, memberId, dueDate });
        Assert.True(201 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.ReadJsonAsync()).GetProperty("id").GetString()!;
    }

    /// <summary>The member's current balance (LED-3), read as the admin.</summary>
    public static async Task<long> BalanceOfAsync(this ToolshedApp app, string memberId) =>
        (await (await app.Admin().GetAsync($"/members/{memberId}")).ReadJsonAsync()).GetProperty("balanceCents").GetInt64();
}
