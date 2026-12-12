namespace Toolshed.Reservations;

/// <summary>
/// RES-6: the intervals during which a tool is blocked, as rows of <c>(tool_id, start_date, end_date, kind)</c> with
/// half-open <c>[start_date, end_date)</c> and <c>kind</c> <c>reservation</c> or <c>loan</c>. Parameterised by
/// <c>@today</c>. Used by TOOL-5 (a tool with any blocking interval is in use), TOOL-7, TOOL-8 and RES-3 rule 5.
/// </summary>
public static class BlockingIntervals
{
    // A reserved reservation that started before today has expired (RES-8). The expiry sweep normally changes its status
    // before any handler runs; the date condition keeps this query right on its own. An overdue loan blocks until it is
    // returned: through today, so up to today + 1.
    public const string Sql = """
        select r.tool_id, r.start_date, r.end_date, 'reservation' as kind
        from reservations r
        where r.status = 'reserved' and r.start_date >= @today::date
        union all
        select l.tool_id, l.checkout_date, greatest(l.due_date, @today::date + 1), 'loan'
        from loans l
        where l.status = 'active'
        """;
}
