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

    [Theory]
    [InlineData(typeof(GitCli), "SmallFactory.Infrastructure")]
    [InlineData(typeof(Proc), "SmallFactory.Infrastructure")]
    [InlineData(typeof(FileRunStore), "SmallFactory.Infrastructure")]
    [InlineData(typeof(Journal), "SmallFactory.Infrastructure")]
    [InlineData(typeof(ClaudeAgent), "SmallFactory.Infrastructure")]
    [InlineData(typeof(FileTokenBudgetPolicyLoader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(ClaudeReader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(CodexReader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(OpenRouterReader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(UnreadableException), "SmallFactory.Infrastructure")]
    [InlineData(typeof(FlowLoader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(FlowDoc), "SmallFactory.Infrastructure")]
    [InlineData(typeof(RecoveryDoc), "SmallFactory.Infrastructure")]
    [InlineData(typeof(StepDoc), "SmallFactory.Infrastructure")]
    [InlineData(typeof(FlowFileLoader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(RulesEngineRouter), "SmallFactory.Infrastructure")]
    [InlineData(typeof(FileWorkspaceSnapshots), "SmallFactory.Infrastructure")]
    [InlineData(typeof(WorkspaceSnapshot), "SmallFactory.Infrastructure")]
    [InlineData(typeof(DiskFiles), "SmallFactory.Infrastructure")]
    [InlineData(typeof(QuestionAnswers), "SmallFactory.Infrastructure")]
    [InlineData(typeof(QuestionList), "SmallFactory.Infrastructure")]
    [InlineData(typeof(Question), "SmallFactory.Infrastructure")]
    public void Type_lives_in_its_layer(Type type, string layer)
    {
        Assert.Equal(layer, type.Assembly.GetName().Name);
        Assert.Equal(layer, type.Namespace);
    }
}
