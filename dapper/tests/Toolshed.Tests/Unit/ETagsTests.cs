using Toolshed.Infrastructure.Http;

namespace Toolshed.Tests.Unit;

public class ETagsTests
{
    [Fact]
    public void Moving_text_between_adjacent_parts_changes_the_etag()
    {
        Assert.NotEqual(ETags.Compute("a\u001fb", "c"), ETags.Compute("a", "b\u001fc"));
    }

    [Fact]
    public void Null_differs_from_every_string()
    {
        Assert.NotEqual(ETags.Compute("x", null), ETags.Compute("x", "\u0000"));
        Assert.NotEqual(ETags.Compute("x", null), ETags.Compute("x", ""));
    }

    [Fact]
    public void Same_values_give_the_same_strong_etag()
    {
        var etag = ETags.Compute("id", 300L, new[] { "a", "b" }, false);

        Assert.Equal(etag, ETags.Compute("id", 300L, new[] { "a", "b" }, false));
        Assert.Matches("^\"[A-Za-z0-9_-]+\"$", etag);
    }

    [Fact]
    public void List_boundaries_count()
    {
        Assert.NotEqual(ETags.Compute(new[] { "a,b" }), ETags.Compute(new[] { "a", "b" }));
    }
}
