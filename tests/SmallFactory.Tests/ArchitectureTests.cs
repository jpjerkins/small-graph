namespace SmallFactory.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Cli_does_not_reference_tomlyn() =>
        Assert.DoesNotContain(typeof(Cli).Assembly.GetReferencedAssemblies(), a => a.Name == "Tomlyn");
}
