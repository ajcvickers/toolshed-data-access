using System.Text.Json;
using Toolshed.Tests.Support;

namespace Toolshed.Tests;

/// <summary>
/// Concurrency at a larger scale than the per-requirement bursts: many mixed requests at once, then the invariants the
/// spec promises are checked on the final state (RES-4: as if the requests ran in some serial order).
/// </summary>
public class ConcurrencyTests(ApiFixture fixture) : ApiTest(fixture)
{
    private const int Parallelism = 32; // below the connection limits of the test database server

    private static async Task<List<Resp>> RunAsync(int count, Func<int, Task<Resp>> request)
    {
        using var gate = new SemaphoreSlim(Parallelism);
        return (await Task.WhenAll(Enumerable.Range(0, count).Select(async i =>
        {
            await gate.WaitAsync();
            try { return await request(i); }
            finally { gate.Release(); }
        }))).ToList();
    }

    private async Task<List<JsonElement>> AllAsync(string path)
    {
        var items = new List<JsonElement>();
        string? cursor = null;
        do
        {
            var page = await Api.Get(path + "&limit=100" + (cursor is null ? "" : "&cursor=" + cursor));
            items.AddRange(page.Json.GetProperty("items").EnumerateArray());
            var next = page.Json.GetProperty("nextCursor");
            cursor = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
        }
        while (cursor is not null);
        return items;
    }

    /// <summary>Few members and many free dates: the active-item limit (RES-3 rule 4) is decided under race.</summary>
    [Fact]
    public async Task RES_4_two_hundred_concurrent_bookings_by_four_members_keep_the_active_item_limit()
    {
        await BookConcurrentlyAndCheckAsync(memberCount: 4, toolCount: 8, startDays: 25, seed: 6);
    }

    /// <summary>Many members on two tools over a week: tool overlap (RES-3 rule 5, RES-6) is decided under race.</summary>
    [Fact]
    public async Task RES_4_two_hundred_concurrent_bookings_of_two_tools_never_overlap()
    {
        await BookConcurrentlyAndCheckAsync(memberCount: 60, toolCount: 2, startDays: 6, seed: 7);
    }

    /// <summary>Runs 200 random reservations and walk-ins, 32 at a time, then checks every invariant on the final state.</summary>
    private async Task BookConcurrentlyAndCheckAsync(int memberCount, int toolCount, int startDays, int seed)
    {
        var members = new List<NewMember>();
        for (var i = 0; i < memberCount; i++) members.Add(await Api.NewMemberAsync());
        var tools = new List<string>();
        for (var i = 0; i < toolCount; i++) tools.Add((await Api.NewToolAsync()).Id);

        var random = new Random(seed);
        var plan = Enumerable.Range(0, 200).Select(_ =>
        (
            Member: members[random.Next(members.Count)],
            Tool: tools[random.Next(tools.Count)],
            Start: random.Next(0, startDays),
            Days: random.Next(1, 4),
            WalkIn: random.Next(5) == 0
        )).ToList();

        var responses = await RunAsync(plan.Count, i =>
        {
            var p = plan[i];
            return p.WalkIn
                ? Api.WalkIn(p.Tool, p.Member.Id, $"2026-03-{1 + p.Days:D2}")
                : Api.Reserve(p.Tool, $"2026-03-{1 + p.Start:D2}", $"2026-03-{1 + p.Start + p.Days:D2}", p.Member.Key);
        });

        // Every request got a defined answer: created, or one of the business-rule conflicts. No 5xx, no deadlock.
        string[] conflicts = ["reservation-conflict", "active-limit-exceeded", "tool-unavailable"];
        foreach (var r in responses)
            Assert.True(r.Status == 201 || (r.Status == 409 && conflicts.Contains(r.ProblemType)), r.ToString());

        var reserved = await AllAsync("/reservations?status=reserved");
        var active = await AllAsync("/loans?status=active");
        // No lost writes: everything created is there.
        Assert.Equal(responses.Count(r => r.Status == 201), reserved.Count + active.Count);

        // RES-3 rule 4: at most three active items per member.
        var perMember = reserved.Select(r => r.GetProperty("memberId").GetString())
            .Concat(active.Select(l => l.GetProperty("member").GetProperty("id").GetString()))
            .GroupBy(id => id);
        Assert.All(perMember, g => Assert.InRange(g.Count(), 1, 3));

        // RES-6: no two blocking intervals of a tool overlap (today is 2026-03-01, so loans end at max(due, 03-02)).
        var intervals = reserved
            .Select(r => (Tool: r.GetProperty("toolId").GetString()!, From: r.GetProperty("startDate").GetString()!,
                To: r.GetProperty("endDate").GetString()!))
            .Concat(active.Select(l => (Tool: l.GetProperty("tool").GetProperty("id").GetString()!,
                From: l.GetProperty("checkoutDate").GetString()!,
                To: string.CompareOrdinal(l.GetProperty("dueDate").GetString(), "2026-03-02") > 0
                    ? l.GetProperty("dueDate").GetString()! : "2026-03-02")));
        foreach (var tool in intervals.GroupBy(i => i.Tool))
        {
            var sorted = tool.OrderBy(i => i.From, StringComparer.Ordinal).ToList();
            for (var i = 1; i < sorted.Count; i++)
                Assert.True(string.CompareOrdinal(sorted[i - 1].To, sorted[i].From) <= 0, $"{tool.Key}: overlapping intervals");
        }
    }

    [Fact]
    public async Task IDEM_4_fifty_concurrent_requests_with_one_key_pay_once()
    {
        var m = await Api.NewMemberAsync();
        var responses = await RunAsync(50, _ => Api.Pay(m.Id, 7, idempotencyKey: "burst"));

        Assert.All(responses, r => Assert.True(r.Status == 201 || r.ProblemType == "idempotency-key-in-progress", r.ToString()));
        Assert.Single(responses.Where(r => r.Status == 201).Select(r => r.RawBody).Distinct());
        Assert.Equal(-7, await Api.BalanceAsync(m.Id));
    }
}
