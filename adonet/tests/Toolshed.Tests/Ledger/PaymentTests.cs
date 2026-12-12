using System.Text.Json;
using Toolshed.Tests.Infrastructure;
using Toolshed.Tests.Loans;

namespace Toolshed.Tests.Ledger;

public class PaymentTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private Task<HttpResponseMessage> PayAsync(string memberId, object amountCents, string key = ApiClient.AdminKey) =>
        Api.PostAsync($"/members/{memberId}/payments", key, new { amountCents });

    [Fact]
    public async Task LED4_payment_posts_negative_entry_and_lowers_balance()
    {
        var (_, _, memberId) = await NewLoanAsync(days: 2, fee: 300);

        var response = await PayAsync(memberId, 450);

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Null(response.Headers.Location);
        var entry = await ApiClient.JsonAsync(response);
        Assert.Equal(memberId, Str(entry, "memberId"));
        Assert.Equal("payment", Str(entry, "type"));
        Assert.Equal(-450, entry.GetProperty("amountCents").GetInt64());
        Assert.Equal("2030-03-01T10:00", Str(entry, "postedAt")![..16]);
        Assert.Null(Str(entry, "loanId"));
        Assert.Null(Str(entry, "reservationId"));
        Assert.Null(Str(entry, "waivesEntryId"));
        Assert.Equal(150, await BalanceAsync(memberId));
    }

    [Fact]
    public async Task LED3_balance_can_go_negative()
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        await PayAsync(memberId, 1000);

        Assert.Equal(-1000, await BalanceAsync(memberId));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("10000001")]
    [InlineData("\"5\"")]
    [InlineData("1.5")]
    [InlineData("null")]
    public async Task LED4_amount_must_be_integer_1_to_10000000(string amount)
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        await Problem.AssertValidationAsync(
            await Api.PostAsync($"/members/{memberId}/payments", ApiClient.AdminKey, rawBody: $$"""{"amountCents": {{amount}}}"""),
            "amountCents");
    }

    [Fact]
    public async Task LED4_upper_bound_is_inclusive()
    {
        var (memberId, _) = await Api.CreateMemberAsync();

        Assert.Equal(201, (int)(await PayAsync(memberId, 10000000)).StatusCode);
    }

    [Fact]
    public async Task LED4_member_paying_own_is_403_other_404_missing_404()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        var (otherId, _) = await Api.CreateMemberAsync();

        await Problem.AssertAsync(await PayAsync(memberId, 1, key), 403, "forbidden");
        await Problem.AssertAsync(await PayAsync(otherId, 1, key), 404, "not-found");
        await Problem.AssertAsync(await PayAsync("nobody", 1), 404, "not-found");
    }

    [Fact]
    public async Task RES3_balance_limit_uses_real_charges()
    {
        var (memberId, key) = await Api.CreateMemberAsync();
        await NewLoanAsync(days: 1, fee: 5000, memberId: memberId);
        Assert.Equal(JsonValueKind.Object, (await Api.ReserveAsync(key, await ToolAsync(), Day(1), Day(2))).ValueKind);

        await NewLoanAsync(days: 1, fee: 1, memberId: memberId);

        // Balance 5001 with 3 active items: rule 3 (balance) is checked before rule 4 (active items).
        await Problem.AssertAsync(await Api.PostAsync("/reservations", key, new { toolId = await ToolAsync(), startDate = Day(3), endDate = Day(4) }),
            409, "balance-limit-exceeded");
        await PayAsync(memberId, 1);
        await Problem.AssertAsync(await Api.PostAsync("/reservations", key, new { toolId = await ToolAsync(), startDate = Day(3), endDate = Day(4) }),
            409, "active-limit-exceeded");
    }
}
