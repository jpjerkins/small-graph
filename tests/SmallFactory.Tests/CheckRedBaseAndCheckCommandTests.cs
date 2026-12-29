namespace SmallFactory.Tests;

/// <summary>Runs one deterministic Step directly against a <see cref="GitEnv"/>.</summary>
internal static class DirectStep
{
    public static async Task<JobResult> RunAsync(GitEnv g, Step step, IGit? git = null, string? workspace = null, CancellationToken ct = default)
    {
        using var journal = new Journal(Path.Combine(g.Root, "journal.jsonl"));
        var ctx = new JobContext(step, "4-job", g.JobDir, g.RunDir, workspace ?? g.Ws, Path.Combine(g.RunDir, "intent.md"),
            Path.Combine(g.JobDir, "changes.md"), journal, git ?? new GitCli(), new FileRunStore(g.Root));
        return await new DeterministicRunner().RunAsync(ctx, ct);
    }

    public static Step Command(string action, string command, TimeSpan? timeout = null) =>
        new(action, false, timeout ?? TimeSpan.FromMinutes(5), null, command, null, 0);
}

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
    /// <summary>A workspace apart from the Job directory, so a Runner that damages it still leaves evidence to read.</summary>
    private static string Work(GitEnv g) => Directory.CreateDirectory(Path.Combine(g.Root, "work")).FullName;

    private static async Task<(JobResult R, string Output, string Result)> RunAsync(GitEnv g, string command,
        TimeSpan? timeout = null, string? workspace = null, CancellationToken ct = default)
    {
        var r = await DirectStep.RunAsync(g, DirectStep.Command("CheckCommand", command, timeout), workspace: workspace ?? Work(g), ct: ct);
        var output = Path.Combine(g.JobDir, "command-output.txt");
        return (r, File.Exists(output) ? File.ReadAllText(output) : "", File.ReadAllText(Path.Combine(g.JobDir, "result.md")));
    }

    [Fact]
    public async Task ExitZero_Passes_AndWritesCombinedOutputAndResult()
    {
        using var g = new GitEnv(repo: false);

        var (r, output, result) = await RunAsync(g, "echo to-out; echo to-err >&2");

        var done = GitEnv.Done(r);
        Assert.True(done.Equals(new Completed(Outcome.Pass, "command succeeded")), done.ToString());
        Assert.Contains("to-out", output);
        Assert.Contains("to-err", output);
        Assert.StartsWith("# CheckCommand\n", result);
        Assert.Contains("command succeeded", result);
    }

    [Fact]
    public async Task RunsThroughTheShellInTheWorkspace_WithoutDeletingAnything()
    {
        using var g = new GitEnv(repo: false);
        var existing = Path.Combine(Directory.CreateDirectory(Path.Combine(Work(g), "src")).FullName, "keep.txt");
        File.WriteAllText(existing, "k");

        var (r, _, _) = await RunAsync(g, "test -f src/keep.txt && echo made > made.txt");

        Assert.Equal(Outcome.Pass, GitEnv.Done(r).Outcome);
        Assert.True(File.Exists(existing));
        Assert.True(File.Exists(Path.Combine(Work(g), "made.txt")));
    }

    [Theory]
    [InlineData(1, 12)]
    [InlineData(3, 500)]
    [InlineData(1, 501)]
    public async Task NonZeroExit_FailsWithTheOutputTail(int exit, int length)
    {
        using var g = new GitEnv(repo: false);
        var body = "A" + new string('x', length - 2) + "Z";

        var (r, output, result) = await RunAsync(g, $"echo {body}; exit {exit}");

        var done = GitEnv.Done(r);
        var tail = length > 500 ? "…" + body[^500..] : body;
        Assert.True(done.Equals(new Completed(Outcome.Fail, $"command failed (exit {exit}): {tail}", "command_failed")), done.ToString());
        Assert.Contains(body, output);
        Assert.Contains("command_failed", result);
    }

    [Fact]
    public async Task CannotStart_IsAnExecutionFailure()
    {
        using var g = new GitEnv(repo: false);

        var (r, _, result) = await RunAsync(g, "true", workspace: Path.Combine(g.Root, "absent"));

        Assert.True(r.IsT1, result);
        Assert.StartsWith("could not start /bin/sh: ", r.AsT1.Reason);
    }

    [Fact]
    public async Task Timeout_IsAnExecutionFailure()
    {
        using var g = new GitEnv(repo: false);

        var (r, _, result) = await RunAsync(g, "sleep 30", TimeSpan.FromSeconds(1.2));

        Assert.True(r.IsT1, result);
        Assert.Equal("timed out after 0.02 min", r.AsT1.Reason);
    }

    [Fact]
    public async Task Cancellation_IsInterrupted()
    {
        using var g = new GitEnv(repo: false);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        var (r, _, result) = await RunAsync(g, "sleep 30", ct: cts.Token);

        Assert.True(r.IsT2, result);
    }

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
