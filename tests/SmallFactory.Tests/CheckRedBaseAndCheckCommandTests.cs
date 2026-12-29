namespace SmallFactory.Tests;

public class DiffNamesTests
{
    [Fact]
    public async Task DiffNames_SplitsOnNulTrimsAndDropsEmpty()
    {
        var git = new ScriptedGit(_ => ScriptedGit.Exit(0, "tests/b c.cs\0 tests/a.cs \0\0\n", "noise\n"));

        var names = await new GitCommands(git, TimeSpan.FromMinutes(1), CancellationToken.None).DiffNamesAsync("d", "c1", "tests");

        Assert.Equal(["tests/b c.cs", "tests/a.cs"], names);
    }
}

public class CommitIdTitleTests
{
    [Theory]
    [InlineData("# Intent: Git commands\n\nBody line.\n\n## Requirements\n", "Git commands (red-tests)\n\nBody line.\n\nRun: " + GitEnv.RunId)]
    [InlineData("# Intent: Git commands\n\n## Requirements\n", "Git commands (red-tests)\n\nRun: " + GitEnv.RunId)]
    public async Task CommitStepWithAnId_PutsTheIdInTheTitle(string intent, string expected)
    {
        using var g = new GitEnv();
        File.WriteAllText(Path.Combine(g.RunDir, "intent.md"), intent);
        g.Write("new.txt", "n\n");
        var step = new Step("Commit", false, TimeSpan.FromMinutes(5), null, null, null, 0, Id: "red-tests");

        var done = GitEnv.Done(await DirectStep.RunAsync(g, step));

        Assert.True(done.Outcome.Equals(Outcome.Pass), done.Summary);
        Assert.Equal(expected, GitEnv.Git(g.Ws, "log", "-1", "--format=%B").TrimEnd('\n'));
    }
}

public class CheckCommandLoaderTests
{
    private static Flow Load(string yaml)
    {
        using var env = new TestEnv();
        File.WriteAllText(Path.Combine(env.FlowDir, "policy.json"), "[]");
        env.WriteFlow(yaml);
        return FlowLoader.Load(env.FlowFile);
    }

    private static string LoadError(string yaml) => Assert.Throws<InvalidFlowException>(() => Load(yaml)).Message;

    private const string Minimal = "name: x\nsteps:\n  - action: CheckCommand\n    command: dotnet build\n";

    [Fact]
    public void IsADeterministicActionWithAFifteenMinuteDefault()
    {
        var s = Assert.Single(Load(Minimal).Steps);
        Assert.Equal("CheckCommand", s.Action);
        Assert.False(s.Agentic);
        Assert.Equal("dotnet build", s.Command);
        Assert.Equal(TimeSpan.FromMinutes(15), s.Timeout);
    }

    [Fact]
    public void AcceptsTimeoutIdAndRouteOn()
    {
        var s = Assert.Single(Load("name: x\npolicy: policy.json\nsteps:\n  - action: CheckCommand\n    command: 'true'\n    timeout_minutes: 2\n    id: build\n    route_on: [fail]\n").Steps);
        Assert.Equal(TimeSpan.FromMinutes(2), s.Timeout);
        Assert.Equal("build", s.Id);
        Assert.Equal([Outcome.Fail], s.RouteOn!);
    }

    [Theory]
    [InlineData("coverage_dir", "x")]
    [InlineData("min_line_rate", "0.5")]
    [InlineData("test_name", "A.B")]
    [InlineData("expected_failure", "boom")]
    [InlineData("base_commit", "1111111111111111111111111111111111111111")]
    [InlineData("frozen", "true")]
    [InlineData("read_only", "true")]
    [InlineData("confine_to", "tests")]
    [InlineData("only_after_recovery", "true")]
    public void RejectsKeysItDoesNotAccept(string key, string value)
    {
        var m = LoadError(Minimal + $"    {key}: '{value}'\n");
        Assert.Contains("step 1 (CheckCommand)", m);
        Assert.Contains(key, m);
    }

    [Theory]
    [InlineData("")]
    [InlineData("    command: ''\n")]
    [InlineData("    command: '   '\n")]
    public void RequiresACommand(string command) =>
        Assert.Equal("invalid flow: step 1 (CheckCommand): 'command' is required",
            LoadError("name: x\nsteps:\n  - action: CheckCommand\n" + command));

    [Fact]
    public void UnknownActionMessageListsItAmongTheDeterministicActions()
    {
        var m = LoadError("name: x\nsteps:\n  - action: Nope\n");
        Assert.Contains("CheckCommand", m[m.IndexOf("the deterministic Actions are", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void CliDocsDescribeIt() =>
        Assert.Contains("CheckCommand", File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "docs", "cli.md")));
}

public class CheckCommandRunnerTests
{
    [Fact]
    public async Task AfterMoveToWorktree_RunsInTheWorktree()
    {
        using var g = new GitEnv();
        using var env = new TestEnv();
        env.WriteFlow("""
            name: gate
            steps:
              - action: MoveToWorktree
              - action: CheckCommand
                command: 'case "$PWD" in */.small-graph/worktrees/*) true ;; *) false ;; esac'
            """);

        var (code, output, error) = await env.RunAsync(
            ["run", "--flow", env.FlowFile, "--intent", env.Intent, "--workspace", g.Ws, "--runs-dir", env.RunsDir]);

        Assert.True(code == 0, output + error);
        Assert.Contains("command succeeded", output);
    }
}
