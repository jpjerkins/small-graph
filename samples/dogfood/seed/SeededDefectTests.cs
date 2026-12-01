namespace Dogfood.Tests;

public class SeededDefectTests
{
    [Fact]
    public void From_TrimsEdges() =>
        Assert.Equal("-hello-", Slug.From("  Hello  "));
}
