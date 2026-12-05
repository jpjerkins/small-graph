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

    [Theory]
    [InlineData(typeof(Outcome))]
    [InlineData(typeof(RedExpectation))]
    [InlineData(typeof(Completed))]
    [InlineData(typeof(Failed))]
    [InlineData(typeof(Interrupted))]
    [InlineData(typeof(AwaitingAnswers))]
    [InlineData(typeof(JobResult))]
    [InlineData(typeof(ExecStatus))]
    [InlineData(typeof(Step))]
    [InlineData(typeof(RecoveryPath))]
    [InlineData(typeof(Flow))]
    [InlineData(typeof(Reading))]
    [InlineData(typeof(Usage))]
    [InlineData(typeof(Balance))]
    [InlineData(typeof(TokenBudgetPolicy))]
    [InlineData(typeof(Reserve))]
    [InlineData(typeof(Vacation))]
    [InlineData(typeof(Override))]
    [InlineData(typeof(FlowActions))]
    public void Type_lives_in_the_domain(Type type)
    {
        Assert.Equal("SmallFactory.Domain", type.Assembly.GetName().Name);
        Assert.Equal("SmallFactory.Domain", type.Namespace);
    }
}
