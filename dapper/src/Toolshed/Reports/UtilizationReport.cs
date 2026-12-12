using Npgsql;
using Toolshed.Tools;

namespace Toolshed.Reports;

/// <summary>REP-1: one row for every category, in category order (ordinal).</summary>
public static class UtilizationReport
{
    public sealed record Row(string Category, long ToolCount, long LoanDays, decimal Utilization, long RevenueCents);

    /// <summary>
    /// Reads the three figures and combines them; run it in a repeatable-read transaction so they agree. Utilization is the
    /// exact ratio, rounded half away from zero to 4 places, and 0 for a category with no tools.
    /// </summary>
    public static async Task<IReadOnlyList<Row>> ReadAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DateOnly from, DateOnly to, DateOnly today)
    {
        var toolCounts = await ReportQueries.ToolCountsAsync(connection, transaction);
        var loanDays = await ReportQueries.LoanDaysAsync(connection, transaction, from, to, today);
        var revenue = await ReportQueries.RevenueAsync(connection, transaction, from, to);

        var days = to.DayNumber - from.DayNumber;
        return ToolInput.Categories.Select(category =>
        {
            var toolCount = toolCounts.GetValueOrDefault(category);
            var loaned = loanDays.GetValueOrDefault(category);
            var utilization = toolCount == 0 ? 0m : Math.Round((decimal)loaned / (toolCount * days), 4, MidpointRounding.AwayFromZero);
            return new Row(category, toolCount, loaned, utilization, revenue.GetValueOrDefault(category));
        }).ToList();
    }
}
