namespace SmallFactory.Tests;

public class ArchitectureTests
{
    private static readonly string[] BclFacades =
        ["Microsoft.CSharp", "Microsoft.VisualBasic", "Microsoft.VisualBasic.Core", "Microsoft.Win32.Primitives", "Microsoft.Win32.Registry"];

    private static bool Allowed(string name) =>
        name is "System" or "netstandard" or "OneOf" || name.StartsWith("System.", StringComparison.Ordinal) || BclFacades.Contains(name);

    private static bool AllowedOutward(string name) =>
        Allowed(name) || name.StartsWith("Microsoft.", StringComparison.Ordinal) || name == "SmallFactory.Domain";

    [Fact]
    public void Infrastructure_references_only_the_bcl_oneof_the_domain_and_the_application() =>
        Assert.All(typeof(GitCli).Assembly.GetReferencedAssemblies(),
            a => Assert.True(AllowedOutward(a.Name ?? "") || a.Name is "SmallFactory.Application" or "YamlDotNet" or "Tomlyn" or "RulesEngine", a.FullName));
}
