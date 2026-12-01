namespace Dogfood.Tests;

public class SlugTests
{
    [Fact]
    public void From_ReplacesSpacesWithHyphens() =>
        Assert.Equal("hello-world", Slug.From("Hello World"));

    [Fact]
    public void From_Null_Throws() =>
        Assert.Throws<ArgumentNullException>(() => Slug.From(null!));
}
