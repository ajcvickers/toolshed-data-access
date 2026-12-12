using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Loans;

/// <summary>
/// GEN-17, RES-4, LOAN-1: requests that touch the same member and tool through different paths must not deadlock.
/// A booking locks the member and then the tool; a checkout or return locks the reservation or loan and the tool,
/// and its inserts reference the member. Either both succeed, or one gets a 409, never a 500.
/// </summary>
public class LockOrderTests(ApiFixture fixture) : LoanTestBase(fixture)
{
    private const int Rounds = 20;

    [Fact]
    public async Task RES4_checkout_racing_a_booking_for_the_same_member_and_tool_never_fails_with_500()
    {
        var pairs = new List<(string ReservationId, string ToolId, string MemberId)>();
        for (var i = 0; i < Rounds; i++)
        {
            var toolId = await ToolAsync();
            var (memberId, _) = await Api.CreateMemberAsync();
            var reservation = await Api.ReserveAsync(ApiClient.AdminKey, toolId, Day(0), Day(1), memberId);
            pairs.Add((ApiClient.Id(reservation), toolId, memberId));
        }

        foreach (var (reservationId, toolId, memberId) in pairs)
        {
            var responses = await Task.WhenAll(
                CheckoutAsync(reservationId),
                Api.PostAsync("/reservations", ApiClient.AdminKey, new { toolId, memberId, startDate = Day(2), endDate = Day(3) }));

            Assert.All(responses, r => Assert.Equal(201, (int)r.StatusCode));
        }
    }

    [Fact]
    public async Task RES4_late_return_racing_a_booking_for_the_same_member_and_tool_never_fails_with_500()
    {
        var loans = new List<(string LoanId, string ToolId, string MemberId)>();
        for (var i = 0; i < Rounds; i++) loans.Add(await NewLoanAsync(days: 1));
        await MoveClockAsync("2030-03-04T09:00:00Z");

        foreach (var (loanId, toolId, memberId) in loans)
        {
            var responses = await Task.WhenAll(
                ReturnAsync(loanId),
                Api.PostAsync("/reservations", ApiClient.AdminKey, new { toolId, memberId, startDate = Day(4), endDate = Day(5) }));

            Assert.Equal(200, (int)responses[0].StatusCode);
            Assert.Equal(201, (int)responses[1].StatusCode);
        }
    }
}
