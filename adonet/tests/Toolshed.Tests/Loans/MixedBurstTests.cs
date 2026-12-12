using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

/// <summary>
/// GEN-17: a burst mixing every write path on one member and a few tools. Whatever the interleaving, nothing fails
/// with 5xx, and the outcome respects the invariants of some serial order.
/// </summary>
public class MixedBurstTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    [Fact]
    public async Task RES4_mixed_bursts_never_500_and_keep_the_invariants()
    {
        for (var round = 0; round < 5; round++)
        {
            await Api.ResetAsync();
            var (memberId, key) = await Api.CreateMemberAsync();
            var tools = new List<string>();
            for (var i = 0; i < 4; i++) tools.Add(await ToolAsync(new { dailyFeeCents = 10 }));
            var reservation = ApiClient.Id(await Api.ReserveAsync(key, tools[0], Day(0), Day(1)));
            var (loanId, loanTool, _) = await NewLoanAsync(days: 1, memberId: memberId);
            var (otherLoan, _, _) = await NewLoanAsync(days: 1);

            var requests = new List<Task<HttpResponseMessage>>
            {
                CheckoutAsync(reservation),
                Api.PostAsync($"/reservations/{reservation}/cancel", ApiClient.AdminKey),
                ReturnAsync(loanId),
                ReturnAsync(otherLoan),
                Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, new { amountCents = 5 }),
                Api.PatchAsync($"/members/{memberId}", ApiClient.AdminKey, new { displayName = $"R{round}" },
                    headers: ApiClient.IfMatch(await Api.ETagOfAsync($"/members/{memberId}"))),
            };
            foreach (var tool in tools.Append(loanTool))
            {
                requests.Add(WalkInAsync(tool, memberId, Day(2)));
                requests.Add(Api.PostAsync("/reservations", key, new { toolId = tool, startDate = Day(1), endDate = Day(3) }));
            }

            var responses = await Task.WhenAll(requests);

            foreach (var r in responses)
                Assert.True((int)r.StatusCode < 500, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
            var reserved = await AllAsync("/reservations?status=reserved");
            var activeLoans = await AllAsync("/loans?status=active");
            var active = reserved.Count(r => Str(r, "memberId") == memberId)
                + activeLoans.Count(l => l.GetProperty("member").GetProperty("id").GetString() == memberId);
            Assert.True(active <= 3, $"member has {active} active items");
            Assert.DoesNotContain(reserved, a => reserved.Any(b => string.CompareOrdinal(Str(a, "id"), Str(b, "id")) < 0
                && Str(a, "toolId") == Str(b, "toolId")
                && string.CompareOrdinal(Str(a, "startDate"), Str(b, "endDate")) < 0
                && string.CompareOrdinal(Str(b, "startDate"), Str(a, "endDate")) < 0));
            Assert.Equal(activeLoans.Count,
                activeLoans.Select(l => l.GetProperty("tool").GetProperty("id").GetString()).Distinct().Count());
        }
    }
}
