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

    private static bool AllowedOutward(string name) =>
        Allowed(name) || name.StartsWith("Microsoft.", StringComparison.Ordinal) || name == "SmallFactory.Domain";

    [Fact]
    public void Application_references_only_the_bcl_oneof_and_the_domain() =>
        Assert.All(typeof(IGit).Assembly.GetReferencedAssemblies(), a => Assert.True(AllowedOutward(a.Name ?? ""), a.FullName));

    [Fact]
    public void Infrastructure_references_only_the_bcl_oneof_the_domain_and_the_application() =>
        Assert.All(typeof(GitCli).Assembly.GetReferencedAssemblies(),
            a => Assert.True(AllowedOutward(a.Name ?? "") || a.Name is "SmallFactory.Application" or "YamlDotNet" or "Tomlyn" or "RulesEngine", a.FullName));

    [Fact]
    public void Cli_does_not_reference_tomlyn() =>
        Assert.DoesNotContain(typeof(Cli).Assembly.GetReferencedAssemblies(), a => a.Name == "Tomlyn");

    [Theory]
    [InlineData(typeof(IGit), "SmallFactory.Application")]
    [InlineData(typeof(ProcResult), "SmallFactory.Application")]
    [InlineData(typeof(ProcStatus), "SmallFactory.Application")]
    [InlineData(typeof(GitRefs), "SmallFactory.Application")]
    [InlineData(typeof(GitCli), "SmallFactory.Infrastructure")]
    [InlineData(typeof(Proc), "SmallFactory.Infrastructure")]
    [InlineData(typeof(RunRecord), "SmallFactory.Application")]
    [InlineData(typeof(JobRecord), "SmallFactory.Application")]
    [InlineData(typeof(StepRecord), "SmallFactory.Application")]
    [InlineData(typeof(ApprovalRecord), "SmallFactory.Application")]
    [InlineData(typeof(AwaitingRecord), "SmallFactory.Application")]
    [InlineData(typeof(IntentRef), "SmallFactory.Application")]
    [InlineData(typeof(IRunStore), "SmallFactory.Application")]
    [InlineData(typeof(IJournal), "SmallFactory.Application")]
    [InlineData(typeof(FileRunStore), "SmallFactory.Infrastructure")]
    [InlineData(typeof(Journal), "SmallFactory.Infrastructure")]
    [InlineData(typeof(IAgent), "SmallFactory.Application")]
    [InlineData(typeof(AgentRequest), "SmallFactory.Application")]
    [InlineData(typeof(AgentMode), "SmallFactory.Application")]
    [InlineData(typeof(AgentReply), "SmallFactory.Application")]
    [InlineData(typeof(AgentResult), "SmallFactory.Application")]
    [InlineData(typeof(ClaudeAgent), "SmallFactory.Infrastructure")]
    [InlineData(typeof(ICapacitySource), "SmallFactory.Application")]
    [InlineData(typeof(IApiCapacity), "SmallFactory.Application")]
    [InlineData(typeof(ISubscriptionCapacity), "SmallFactory.Application")]
    [InlineData(typeof(AgentCapacity), "SmallFactory.Application")]
    [InlineData(typeof(CapacityCheck), "SmallFactory.Application")]
    [InlineData(typeof(ITokenBudgetPolicyLoader), "SmallFactory.Application")]
    [InlineData(typeof(TokenBudgetPolicyException), "SmallFactory.Application")]
    [InlineData(typeof(FileTokenBudgetPolicyLoader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(ClaudeReader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(CodexReader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(OpenRouterReader), "SmallFactory.Infrastructure")]
    [InlineData(typeof(UnreadableException), "SmallFactory.Infrastructure")]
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

    [Fact]
    public void Only_GitCli_starts_git()
    {
        var hits = Directory.EnumerateFiles(Path.Combine(TestEnv.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => Enumerable.Repeat(Path.GetFileName(f), File.ReadAllText(f).Split("ProcessStartInfo(\"git\")").Length - 1));
        Assert.Equal("GitCli.cs", Assert.Single(hits));
    }

    [Theory]
    [InlineData("run.yaml")]
    [InlineData("journal.jsonl")]
    [InlineData("intent.md")]
    public void Only_FileRunStore_names_the_run_files(string name)
    {
        var hits = Directory.EnumerateFiles(Path.Combine(TestEnv.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains($"\"{name}\"")).Select(f => Path.GetFileName(f));
        Assert.Equal("FileRunStore.cs", Assert.Single(hits));
    }
}
