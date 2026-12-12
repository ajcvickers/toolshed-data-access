using Toolshed.Api.Features.Loans;

namespace Toolshed.Tests.Unit;

public class FeesTests
{
    private static readonly DateOnly Mar10 = new(2030, 3, 10);
    private static readonly DateOnly Mar13 = new(2030, 3, 13);

    [Fact]
    public void LOAN2_rental_fee_is_daily_fee_times_days() => Assert.Equal(900, Fees.Rental(300, Mar10, Mar13));

    [Fact]
    public void LOAN4_late_fee_is_twice_daily_fee_per_day_late() => Assert.Equal(1200, Fees.Late(300, Mar13, Mar13.AddDays(2)));

    [Fact]
    public void LOAN4_no_late_fee_on_or_before_due_date()
    {
        Assert.Equal(0, Fees.Late(300, Mar13, Mar13));
        Assert.Equal(0, Fees.Late(300, Mar13, Mar10));
    }
}
