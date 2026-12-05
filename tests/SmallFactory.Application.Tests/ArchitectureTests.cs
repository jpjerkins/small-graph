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
    public void Application_references_only_the_bcl_oneof_and_the_domain() =>
        Assert.All(typeof(IGit).Assembly.GetReferencedAssemblies(), a => Assert.True(AllowedOutward(a.Name ?? ""), a.FullName));

    [Theory]
    [InlineData(typeof(IGit), "SmallFactory.Application")]
    [InlineData(typeof(ProcResult), "SmallFactory.Application")]
    [InlineData(typeof(ProcStatus), "SmallFactory.Application")]
    [InlineData(typeof(GitRefs), "SmallFactory.Application")]
    [InlineData(typeof(RunRecord), "SmallFactory.Application")]
    [InlineData(typeof(JobRecord), "SmallFactory.Application")]
    [InlineData(typeof(StepRecord), "SmallFactory.Application")]
    [InlineData(typeof(ApprovalRecord), "SmallFactory.Application")]
    [InlineData(typeof(AwaitingRecord), "SmallFactory.Application")]
    [InlineData(typeof(IntentRef), "SmallFactory.Application")]
    [InlineData(typeof(IRunStore), "SmallFactory.Application")]
    [InlineData(typeof(IJournal), "SmallFactory.Application")]
    [InlineData(typeof(IAgent), "SmallFactory.Application")]
    [InlineData(typeof(AgentRequest), "SmallFactory.Application")]
    [InlineData(typeof(AgentMode), "SmallFactory.Application")]
    [InlineData(typeof(AgentReply), "SmallFactory.Application")]
    [InlineData(typeof(AgentResult), "SmallFactory.Application")]
    [InlineData(typeof(ICapacitySource), "SmallFactory.Application")]
    [InlineData(typeof(IApiCapacity), "SmallFactory.Application")]
    [InlineData(typeof(ISubscriptionCapacity), "SmallFactory.Application")]
    [InlineData(typeof(AgentCapacity), "SmallFactory.Application")]
    [InlineData(typeof(CapacityCheck), "SmallFactory.Application")]
    [InlineData(typeof(ITokenBudgetPolicyLoader), "SmallFactory.Application")]
    [InlineData(typeof(TokenBudgetPolicyException), "SmallFactory.Application")]
    [InlineData(typeof(FlowEngine), "SmallFactory.Application")]
    [InlineData(typeof(RunResult), "SmallFactory.Application")]
    [InlineData(typeof(ApprovalRefusedException), "SmallFactory.Application")]
    [InlineData(typeof(IRunner), "SmallFactory.Application")]
    [InlineData(typeof(JobContext), "SmallFactory.Application")]
    [InlineData(typeof(Loops), "SmallFactory.Application")]
    [InlineData(typeof(OpenLoop), "SmallFactory.Application")]
    [InlineData(typeof(Changes), "SmallFactory.Application")]
    [InlineData(typeof(InvalidQuestionsException), "SmallFactory.Application")]
    [InlineData(typeof(InvalidFlowException), "SmallFactory.Application")]
    [InlineData(typeof(WorktreePaths), "SmallFactory.Application")]
    [InlineData(typeof(IFlowLoader), "SmallFactory.Application")]
    [InlineData(typeof(IRecoveryRouter), "SmallFactory.Application")]
    [InlineData(typeof(RecoveryDecision), "SmallFactory.Application")]
    [InlineData(typeof(IWorkspaceSnapshots), "SmallFactory.Application")]
    [InlineData(typeof(IWorkspaceSnapshot), "SmallFactory.Application")]
    [InlineData(typeof(IFileReader), "SmallFactory.Application")]
    [InlineData(typeof(IAnswerCheck), "SmallFactory.Application")]
    public void Type_lives_in_its_layer(Type type, string layer)
    {
        Assert.Equal(layer, type.Assembly.GetName().Name);
        Assert.Equal(layer, type.Namespace);
    }
}
