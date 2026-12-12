using Toolshed.Tests.Support;

namespace Toolshed.Tests;

/// <summary>GEN-8: when a request has several problems, the first applicable step decides.</summary>
public class PrecedenceTests(ApiFixture fixture) : ApiTest(fixture)
{
    [Fact]
    public async Task GEN_8_unauthenticated_beats_everything()
    {
        Assert.Equal(401, (await Api.Patch("/tools/nope", new { name = 5 }, key: null)).Status);
        Assert.Equal(401, (await Api.Post("/loans", new { }, key: "wrong", idempotencyKey: "a b")).Status);
    }

    [Fact]
    public async Task GEN_8_404_beats_403()
    {
        var m = await Api.NewMemberAsync();
        var other = await Api.NewMemberAsync();
        var othersLoan = await Api.WalkInOk((await Api.NewToolAsync()).Id, other.Id, "2026-03-03");
        var ownLoan = await Api.WalkInOk((await Api.NewToolAsync()).Id, m.Id, "2026-03-03");
        Assert.Equal("not-found", (await Api.Return(othersLoan, key: m.Key)).ProblemType);
        Assert.Equal("forbidden", (await Api.Return(ownLoan, key: m.Key)).ProblemType);
        Assert.Equal("not-found", (await Api.Patch("/tools/nope", new { }, key: m.Key)).ProblemType);
    }

    [Fact]
    public async Task GEN_8_403_beats_suspended()
    {
        var m = await Api.NewMemberAsync();
        await Api.SuspendAsync(m.Id);
        Assert.Equal("forbidden", (await Api.Post("/tools", new { }, key: m.Key)).ProblemType);
        Assert.Equal("forbidden", (await Api.Post("/loans", new { }, key: m.Key)).ProblemType);
        var other = await Api.NewMemberAsync();
        Assert.Equal("forbidden", (await Api.Reserve("x", "y", "z", m.Key, other.Id)).ProblemType);
    }

    [Fact]
    public async Task GEN_8_suspended_beats_precondition_and_validation()
    {
        var s = await Api.NewMemberAsync("staff");
        await Api.SuspendAsync(s.Id);
        var t = await Api.NewToolAsync();
        Assert.Equal("member-suspended", (await Api.Patch($"/tools/{t.Id}", new { name = 5 }, key: s.Key)).ProblemType);
        Assert.Equal("member-suspended", (await Api.Delete($"/tools/{t.Id}", key: s.Key)).ProblemType);
        Assert.Equal("member-suspended", (await Api.Post("/tools", new { }, key: s.Key)).ProblemType);
    }

    [Fact]
    public async Task GEN_8_precondition_beats_validation()
    {
        var t = await Api.NewToolAsync();
        Assert.Equal("precondition-required", (await Api.Patch($"/tools/{t.Id}", new { name = 5 })).ProblemType);
        Assert.Equal("precondition-failed", (await Api.Patch($"/tools/{t.Id}", new { name = 5 }, ifMatch: "\"x\"")).ProblemType);
        var m = await Api.NewMemberAsync();
        Assert.Equal("precondition-required", (await Api.Patch($"/members/{m.Id}", new { displayName = 5 })).ProblemType);
    }

    [Fact]
    public async Task GEN_8_validation_beats_cursor()
    {
        Assert.Equal("validation", (await Api.Get("/tools?limit=0&cursor=garbagegarbagegarbage")).ProblemType);
        Assert.Equal("validation", (await Api.Get("/members?role=x&cursor=garbagegarbagegarbage")).ProblemType);
    }

    [Fact]
    public async Task GEN_8_validation_beats_business_rules()
    {
        var t = await Api.NewToolAsync();
        await Api.Delete($"/tools/{t.Id}", ifMatch: t.ETag);
        Assert.Equal("validation", (await Api.Reserve(t.Id, "2026-03-10", "2026-03-10")).ProblemType);
    }

    [Fact]
    public async Task GEN_8_business_rule_order_for_checkout()
    {
        var t = await Api.NewToolAsync();
        var reservationId = await Api.ReserveOk(t.Id, "2026-03-05", "2026-03-06");
        await Api.Patch($"/tools/{t.Id}", new { condition = "broken" }, ifMatch: t.ETag);
        Assert.Equal("invalid-state", (await Api.Post("/loans", new { reservationId })).ProblemType);
    }

    [Fact]
    public async Task GEN_8_idempotency_replay_beats_404()
    {
        var first = await Api.Pay("nope", 5, idempotencyKey: "p1");
        Assert.Equal(404, first.Status);
        Assert.Equal("idempotency-key-reuse", (await Api.Pay("nope2", 5, idempotencyKey: "p1")).ProblemType);
    }
}
