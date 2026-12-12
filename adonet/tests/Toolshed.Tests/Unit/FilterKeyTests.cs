using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Unit;

public class FilterKeyTests
{
    [Fact]
    public void PAGE3_repeated_values_compare_as_a_set() =>
        Assert.Equal(
            new FilterKey().AddSet("tag", ["b", "a", "a"]).Build(),
            new FilterKey().AddSet("tag", ["a", "b"]).Build());

    [Fact]
    public void PAGE3_parameter_order_does_not_matter() =>
        Assert.Equal(
            new FilterKey().Add("x", "5").Add("y", "1").Build(),
            new FilterKey().Add("y", "1").Add("x", "5").Build());

    [Fact]
    public void PAGE3_absent_and_empty_set_are_the_same() =>
        Assert.Equal(new FilterKey().AddSet("tag", []).Add("q", null).Build(), new FilterKey().Build());

    [Fact]
    public void PAGE3_different_values_differ()
    {
        Assert.NotEqual(new FilterKey().Add("x", "5").Build(), new FilterKey().Add("x", "6").Build());
        Assert.NotEqual(new FilterKey().AddSet("role", ["a,b"]).Build(), new FilterKey().AddSet("role", ["a", "b"]).Build());
        Assert.NotEqual(new FilterKey().Add("a", "1").Build(), new FilterKey().Add("b", "1").Build());
    }
}
