namespace Dogfood.Tests;

public class ObsoleteSlugTests
{
    [Theory]
    [InlineData("Hello World", "hello-world")]
    [InlineData("ALL CAPS", "all-caps")]
    [InlineData("one two three", "one-two-three")]
    [InlineData("Many   Spaces", "many---spaces")]
    [InlineData("x y", "x-y")]
    public void From_ExistingExamples(string input, string expected) => Assert.Equal(expected, Slug.From(input));
}
