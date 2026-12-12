namespace Toolshed.Api.Features.Reports;

/// <summary>REP-1 utilization arithmetic.</summary>
public static class Utilization
{
    private const long Scale = 10_000; // four decimal places

    /// <summary>
    /// <c>loanDays / (toolCount × days)</c>, computed exactly in integers and rounded half away from zero to four
    /// decimal places; 0 when there are no tools.
    /// </summary>
    public static decimal Ratio(long loanDays, long toolCount, int days)
    {
        if (toolCount == 0) return 0m;
        var denominator = toolCount * days;
        // round(n / d) for non-negative n is floor((2n + d) / 2d).
        var scaled = (2 * loanDays * Scale + denominator) / (2 * denominator);
        return scaled / (decimal)Scale;
    }
}
