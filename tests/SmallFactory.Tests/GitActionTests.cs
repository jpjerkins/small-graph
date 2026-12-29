namespace SmallFactory.Tests;

public class GitActionFlowTests
{
    public static readonly TheoryData<string> NewActions = new() { "Commit", "Push", "MoveToWorktree", "MergeToMain", "CleanUpWorktree" };

    /// <summary>Steps a new Action needs before it so the ordering rules are satisfied.</summary>
    private static string Prelude(string action) => action switch
    {
        "MergeToMain" => "  - action: MoveToWorktree\n",
        "CleanUpWorktree" => "  - action: MoveToWorktree\n  - action: MergeToMain\n",
        _ => "",
    };

    private static Flow Load(string stepYaml)
    {
        using var env = new TestEnv();
        env.WriteFlow("name: x\nsteps:\n" + stepYaml);
        return FlowLoader.Load(env.FlowFile);
    }

    private static string LoadError(string stepYaml)
    {
        using var env = new TestEnv();
        env.WriteFlow("name: x\nsteps:\n" + stepYaml);
        return Assert.Throws<InvalidFlowException>(() => FlowLoader.Load(env.FlowFile)).Message;
    }

    [Fact]
    public void NamesAreExposed()
    {
        Assert.Equal("Commit", FlowActions.Commit);
        Assert.Equal("Push", FlowActions.Push);
        Assert.Equal("MoveToWorktree", FlowActions.MoveToWorktree);
        Assert.Equal("MergeToMain", FlowActions.MergeToMain);
        Assert.Equal("CleanUpWorktree", FlowActions.CleanUpWorktree);
    }

    [Theory]
    [MemberData(nameof(NewActions))]
    public void AcceptedAsDeterministicStepWithFiveMinuteDefault(string action)
    {
        var s = Load(Prelude(action) + $"  - action: {action}\n").Steps[^1];
        Assert.Equal(action, s.Action);
        Assert.False(s.Agentic);
        Assert.Equal(TimeSpan.FromMinutes(5), s.Timeout);
    }

    [Theory]
    [MemberData(nameof(NewActions))]
    public void TimeoutMinutesOverridesDefault(string action) =>
        Assert.Equal(TimeSpan.FromMinutes(2), Load(Prelude(action) + $"  - action: {action}\n    timeout_minutes: 2\n").Steps[^1].Timeout);

    [Theory]
    [InlineData("Commit", "command: 'true'")]
    [InlineData("Commit", "coverage_dir: cov")]
    [InlineData("Commit", "min_line_rate: 0.5")]
    [InlineData("Push", "command: 'true'")]
    [InlineData("Push", "coverage_dir: cov")]
    [InlineData("Push", "min_line_rate: 0.5")]
    [InlineData("MoveToWorktree", "command: 'true'")]
    [InlineData("MoveToWorktree", "coverage_dir: cov")]
    [InlineData("MoveToWorktree", "min_line_rate: 0.5")]
    [InlineData("MergeToMain", "command: 'true'")]
    [InlineData("MergeToMain", "coverage_dir: cov")]
    [InlineData("MergeToMain", "min_line_rate: 0.5")]
    [InlineData("CleanUpWorktree", "command: 'true'")]
    [InlineData("CleanUpWorktree", "coverage_dir: cov")]
    [InlineData("CleanUpWorktree", "min_line_rate: 0.5")]
    public void CheckTestsKeysAreRejected(string action, string key)
    {
        var yaml = "  - action: /write-tests\n" + Prelude(action) + $"  - action: {action}\n    {key}\n";
        var stepNo = yaml.Split("- action:").Length - 1;
        var m = LoadError(yaml);
        Assert.Contains($"step {stepNo}", m);
        Assert.Contains("only valid for CheckTests", m);
    }

    [Fact]
    public void CommitPushIsNoLongerAnAction()
    {
        var m = LoadError("  - action: CommitPush\n");
        Assert.Contains("unknown action 'CommitPush'", m);
        foreach (var a in new[] { "CheckTests", "Commit", "Push", "MoveToWorktree", "MergeToMain", "CleanUpWorktree" })
            Assert.Contains(a, m);
    }

    [Fact]
    public void UnknownActionErrorListsEveryDeterministicAction()
    {
        var m = LoadError("  - action: Whatever\n");
        Assert.Contains("unknown action 'Whatever'", m);
        foreach (var a in new[] { "CheckTests", "Commit", "Push", "MoveToWorktree", "MergeToMain", "CleanUpWorktree" })
            Assert.Contains(a, m);
    }

    [Theory]
    [InlineData("  - action: MergeToMain\n", "step 1", "MergeToMain", "MoveToWorktree")]
    [InlineData("  - action: MergeToMain\n  - action: MoveToWorktree\n", "step 1", "MergeToMain", "MoveToWorktree")]
    [InlineData("  - action: MoveToWorktree\n  - action: CleanUpWorktree\n", "step 2", "CleanUpWorktree", "MergeToMain")]
    [InlineData("  - action: MoveToWorktree\n  - action: CleanUpWorktree\n  - action: MergeToMain\n", "step 2", "CleanUpWorktree", "MergeToMain")]
    public void WorktreeActionWithoutEarlierPrerequisite_IsRejected(string steps, string at, string action, string missing)
    {
        var m = LoadError(steps);
        Assert.Contains(at, m);
        Assert.Contains(action, m);
        Assert.Contains(missing, m);
    }

    [Fact]
    public void WorktreeActionsInOrder_Load() =>
        Assert.Equal(["MoveToWorktree", "MergeToMain", "CleanUpWorktree"],
            Load("  - action: MoveToWorktree\n  - action: MergeToMain\n  - action: CleanUpWorktree\n").Steps.Select(s => s.Action));
}

public class GitActionDocsTests
{
    [Fact]
    public void CliDocsDescribeTheGitActions()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d.FullName, "SmallFactory.slnx"))) d = d.Parent!;
        var t = File.ReadAllText(Path.Combine(d.FullName, "docs/cli.md"));
        foreach (var s in new[] { "`Commit`", "`Push`", "`MoveToWorktree`", "`MergeToMain`", "`CleanUpWorktree`" })
            Assert.Contains(s, t);
        Assert.Contains("git push", t);
        Assert.Contains("Run: <run id>", t);
        Assert.Contains(".small-graph-coverage", t);
        Assert.Contains("clean", t);
        Assert.Contains(".small-graph/worktrees/<run id>", t);
        Assert.Contains("origin/HEAD", t);
        Assert.Contains("git merge --no-ff --no-edit <run id>", t);
        Assert.Contains("git merge --abort", t);
        Assert.Contains("git worktree remove", t);
        Assert.Contains("git branch -d", t);
        Assert.Contains("worktree:", t);
        Assert.Contains("code-change-v3", t);
    }
}
