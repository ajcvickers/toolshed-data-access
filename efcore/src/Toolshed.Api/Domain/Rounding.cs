namespace Toolshed.Api.Domain;

public static class Rounding
{
    /// <summary>
    /// numerator / denominator, computed exactly and rounded half away from zero to 4 decimal places (REP-1).
    /// 0 when the denominator is 0. Both inputs are non-negative.
    /// </summary>
    public static decimal Ratio4(long numerator, long denominator)
    {
        if (denominator == 0) return 0m;
        var scaled = ((Int128)2 * 10_000 * numerator + denominator) / ((Int128)2 * denominator);
        return (decimal)(long)scaled / 10_000m;
    }
}
