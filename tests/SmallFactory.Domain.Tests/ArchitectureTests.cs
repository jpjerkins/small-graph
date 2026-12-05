namespace SmallFactory.Tests;

public class ArchitectureTests
{
    private static readonly string[] BclFacades =
        ["Microsoft.CSharp", "Microsoft.VisualBasic", "Microsoft.VisualBasic.Core", "Microsoft.Win32.Primitives", "Microsoft.Win32.Registry"];

    private static bool Allowed(string name) =>
        name is "System" or "netstandard" or "OneOf" || name.StartsWith("System.", StringComparison.Ordinal) || BclFacades.Contains(name);

    [Fact]
    public void Domain_references_only_the_bcl_and_oneof() =>
        Assert.All(typeof(JobResult).Assembly.GetReferencedAssemblies(), a => Assert.True(Allowed(a.Name ?? ""), a.FullName));
}
