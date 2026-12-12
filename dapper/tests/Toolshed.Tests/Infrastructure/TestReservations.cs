using System.Net.Http.Json;

namespace Toolshed.Tests.Infrastructure;

public static class TestReservations
{
    /// <summary>The clock every reservation test starts from: 2030-03-01, so "today" is that date.</summary>
    public static readonly DateTime Now = new(2030, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>Sets the clock to <see cref="Now"/> and resets, as tests that need a particular date do (OPS-3).</summary>
    public static async Task StartAtAsync(this ToolshedApp app, DateTime? now = null)
    {
        await app.SetClockAsync(now ?? Now);
        await app.ResetAsync();
    }

    /// <summary>Reserves <paramref name="toolId"/> for <paramref name="who"/> (RES-1) and returns the reservation id.</summary>
    public static async Task<string> ReserveAsync(this ToolshedApp app, TestMember who, string toolId, string startDate, string endDate)
    {
        var response = await app.As(who).PostAsJsonAsync("/reservations", new { toolId, startDate, endDate });
        Assert.True(201 == (int)response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.ReadJsonAsync()).GetProperty("id").GetString()!;
    }
}
