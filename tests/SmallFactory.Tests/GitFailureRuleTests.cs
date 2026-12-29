using System.Reflection;
using SmallFactory;

namespace SmallFactory.Tests;

/// <summary>The 7 deterministic git Actions map a <see cref="GitException"/> by one rule.</summary>
public class GitActionFailureRuleTests
{
    private static readonly string[] Actions =
        ["Commit", "Push", "MoveToWorktree", "MergeToMain", "CleanUpWorktree", "CheckRed", "CheckTestInventory"];

    /// <summary>The start of the git command each Action is made to fail on: one whose non-zero exit is unexpected.</summary>
    private static string Target(string action) => action switch
    {
        "Commit" => "add ",
        "Push" => "push",
        "MoveToWorktree" => "worktree add ",
        "MergeToMain" => "rev-parse --abbrev-ref HEAD",
        "CleanUpWorktree" => "worktree remove ",
        _ => "rev-parse --verify",
    };

    /// <summary>A healthy repository on branch main with nothing yet branched, except for the commands <paramref name="fail"/> answers.</summary>
    private static ScriptedGit Git(Func<string, ProcResult?> fail, TimeSpan delay = default) => new(a =>
    {
        var line = string.Join(' ', a);
        if (fail(line) is { } failed) return failed;
        if (line.StartsWith("rev-parse --verify --quiet")) return ScriptedGit.Exit(1);
        if (line == "diff --cached --quiet") return ScriptedGit.Exit(1);
        if (line == "rev-parse --abbrev-ref HEAD") return ScriptedGit.Exit(0, "main\n");
        if (line == "symbolic-ref refs/remotes/origin/HEAD") return ScriptedGit.Exit(0, "refs/remotes/origin/main\n");
        if (line.StartsWith("rev-parse")) return ScriptedGit.Exit(0, "abc123\n");
        return ScriptedGit.Exit(0, "", $"ran {a[0]}");
    }) { Delay = delay };

    private sealed record Ran(JobResult R, string Output, string Result);

    private static async Task<Ran> RunAsync(GitEnv g, string action, IGit git, TimeSpan? timeout = null)
    {
        var check = action is "CheckRed" or "CheckTestInventory";
        var step = new Step(action, false, timeout ?? TimeSpan.FromMinutes(5), null, check ? "true" : null, null, 0,
            ExpectedRed: action == "CheckRed" ? new RedExpectation("A.B", "boom") : null);
        using var journal = new Journal(Path.Combine(g.Root, "journal.jsonl"));
        var ctx = new JobContext(step, "4-job", g.JobDir, g.RunDir, g.Ws, Path.Combine(g.RunDir, "intent.md"),
            Path.Combine(g.JobDir, "changes.md"), journal, git, new FileRunStore(g.Root));
        var r = await new DeterministicRunner().RunAsync(ctx, CancellationToken.None);
        return new Ran(r, File.ReadAllText(Path.Combine(g.JobDir, "command-output.txt")), File.ReadAllText(Path.Combine(g.JobDir, "result.md")));
    }

    private static bool Cleanup(string line) => line.StartsWith("worktree remove --force") || line == "worktree prune";

    private static void AssertLogsEveryCommandInOrder(ScriptedGit git, string output)
    {
        var lines = git.Calls.Select(c => c.Line).Where(l => !Cleanup(l)).ToList();
        // An argument may span lines (a commit body): order and count by first line, then require each whole command.
        Assert.Equal(lines.Select(l => $"$ git {l.Split('\n')[0]}"),
            output.Split('\n').Where(l => l.StartsWith("$ git ") && !Cleanup(l["$ git ".Length..])));
        Assert.All(lines, l => Assert.Contains($"$ git {l}\n", output));
    }

    public static TheoryData<string, ProcStatus> Cases()
    {
        var data = new TheoryData<string, ProcStatus>();
        foreach (var a in Actions)
            foreach (var s in Enum.GetValues<ProcStatus>())
                data.Add(a, s);
        return data;
    }

    // requirements 5 and 6

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task GitFailureEndsTheJobByTheOneRule(string action, ProcStatus status)
    {
        using var g = new GitEnv(repo: false);
        var git = Git(l => !l.StartsWith(Target(action)) ? null
            : status == ProcStatus.Exited ? ScriptedGit.Exit(128, "", "fatal: boom\n")
            : ScriptedGit.Status(status, "fatal: boom\n", status == ProcStatus.NotStarted ? "no git here" : null));

        var ran = await RunAsync(g, action, git);

        var verb = Target(action).Split(' ')[0];
        switch (status)
        {
            case ProcStatus.Exited:
                var done = GitEnv.Done(ran.R);
                Assert.Equal(Outcome.Fail, done.Outcome);
                Assert.Equal($"git {verb} failed (exit 128): fatal: boom", done.Summary);
                Assert.Null(done.Reason);
                Assert.Contains(done.Summary, ran.Result);
                break;
            case ProcStatus.NotStarted:
                Assert.True(ran.R.IsT1, ran.Result);
                Assert.Equal("could not start git: no git here", ran.R.AsT1.Reason);
                break;
            case ProcStatus.TimedOut:
                Assert.True(ran.R.IsT1, ran.Result);
                Assert.Equal("timed out after 5 min", ran.R.AsT1.Reason);
                break;
            default:
                Assert.True(ran.R.IsT2, ran.Result);
                break;
        }
        Assert.StartsWith($"# {action}\n", ran.Result);
        Assert.Contains("fatal: boom", ran.Output);
        AssertLogsEveryCommandInOrder(git, ran.Output);
    }

    /// <summary>Later failures, in commands whose non-zero exit used to be ignored or reported differently.</summary>
    [Theory]
    [InlineData("Commit", "diff --cached", 128, "git diff failed (exit 128): fatal: boom")]
    [InlineData("Commit", "commit ", 1, "git commit failed (exit 1): fatal: boom")]
    [InlineData("Commit", "rev-parse --short", 128, "git rev-parse failed (exit 128): fatal: boom")]
    [InlineData("MoveToWorktree", "rev-parse --verify --quiet", 128, "git rev-parse failed (exit 128): fatal: boom")]
    [InlineData("CleanUpWorktree", "branch -d", 1, "git branch failed (exit 1): fatal: boom")]
    [InlineData("CheckRed", "ls-files", 128, "git ls-files failed (exit 128): fatal: boom")]
    [InlineData("CheckRed", "worktree add ", 128, "git worktree failed (exit 128): fatal: boom")]
    [InlineData("CheckTestInventory", "rev-parse --show-prefix", 129, "git rev-parse failed (exit 129): fatal: boom")]
    [InlineData("CheckTestInventory", "worktree add ", 128, "git worktree failed (exit 128): fatal: boom")]
    public async Task UnexpectedExitLaterInTheJobFailsItWithTheGitMessage(string action, string command, int exit, string summary)
    {
        using var g = new GitEnv(repo: false);
        var git = Git(l => l.StartsWith(command) ? ScriptedGit.Exit(exit, "", "fatal: boom\n") : null);

        var ran = await RunAsync(g, action, git);

        var done = GitEnv.Done(ran.R);
        Assert.Equal(summary, done.Summary);
        Assert.Equal(Outcome.Fail, done.Outcome);
        Assert.Null(done.Reason);
        AssertLogsEveryCommandInOrder(git, ran.Output);
    }

    [Fact]
    public async Task MergeConflictKeepsItsMessage()
    {
        using var g = new GitEnv(repo: false);
        var git = Git(l => l.StartsWith("merge --no-ff") ? ScriptedGit.Exit(1, "", "CONFLICT in a.txt\n") : null);

        var ran = await RunAsync(g, "MergeToMain", git);

        Assert.Equal("merge conflict (exit 1); merge aborted: CONFLICT in a.txt", GitEnv.Done(ran.R).Summary);
        Assert.Equal($"$ git merge --abort", ran.Output.Split('\n').Last(l => l.StartsWith("$ git ")));
        AssertLogsEveryCommandInOrder(git, ran.Output);
    }

    [Fact]
    public async Task FailedMergeAbortIsReportedAsAGitFailure()
    {
        using var g = new GitEnv(repo: false);
        var git = Git(l => l == "merge --abort" ? ScriptedGit.Exit(128, "", "fatal: cannot abort\n")
            : l.StartsWith("merge ") ? ScriptedGit.Exit(1, "", "CONFLICT\n") : null);

        var ran = await RunAsync(g, "MergeToMain", git);

        var done = GitEnv.Done(ran.R);
        Assert.Equal(Outcome.Fail, done.Outcome);
        Assert.Equal("git merge failed (exit 128): fatal: cannot abort", done.Summary);
        AssertLogsEveryCommandInOrder(git, ran.Output);
    }

    [Fact]
    public async Task GitCommandsOfOneJobShareTheStepsTimeoutBudget()
    {
        using var g = new GitEnv(repo: false);
        var git = Git(_ => null, TimeSpan.FromMilliseconds(30));

        await RunAsync(g, "Commit", git, TimeSpan.FromMinutes(2));

        Assert.Equal(5, git.Calls.Count);
        Assert.True(git.Calls[0].Timeout <= TimeSpan.FromMinutes(2));
        Assert.All(git.Calls.Zip(git.Calls.Skip(1)), p => Assert.True(p.Second.Timeout < p.First.Timeout, $"{p.First.Timeout} then {p.Second.Timeout}"));
    }

    // examples, against real git

    [Fact]
    public async Task PushWithoutUpstream_ReportsGitPushFailed()
    {
        using var g = new GitEnv(upstream: false);

        var (r, _) = await g.RunAsync("Push");

        Assert.StartsWith("git push failed (exit 128): fatal: ", GitEnv.Done(r).Summary);
    }

    [Fact]
    public async Task CommitWhenAddFails_ReportsTheOutputTail()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        g.Write(".git/index.lock", "");

        var (r, _) = await g.RunAsync("Commit");

        var summary = GitEnv.Done(r).Summary;
        Assert.StartsWith("git add failed (exit 128): ", summary);
        Assert.Contains("index.lock", summary);
    }

    // requirement 9

    private static Type Internal(string name) => typeof(Cli).Assembly.GetType("SmallFactory." + name, throwOnError: true)!;

    private static IEnumerable<string> Methods(Type t) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(m => m.Name);

    [Theory]
    [InlineData("Git")]
    [InlineData("DefaultBranch")]
    [InlineData("RemoveWorktree")]
    public void GitSessionNoLongerHas(string method) => Assert.DoesNotContain(method, Methods(Internal("GitSession")));

    [Fact]
    public void GitSessionKeepsShell() => Assert.Contains("Shell", Methods(Internal("GitSession")));

    [Theory]
    [InlineData("GitOut")]
    [InlineData("DefaultBranch")]
    [InlineData("DiffTrees")]
    public void FlowEngineNoLongerHas(string method) => Assert.DoesNotContain(method, Methods(typeof(FlowEngine)));
}

/// <summary>FlowEngine's own git, and what a <see cref="GitException"/> does to approval and to a Run.</summary>
public class FlowEngineGitFailureTests
{
    private sealed class PassRunner(Action<JobContext>? act = null) : IRunner
    {
        public Task<JobResult> RunAsync(JobContext job, CancellationToken ct)
        {
            act?.Invoke(job);
            return Task.FromResult<JobResult>(new Completed(Outcome.Pass, "ok"));
        }
    }

    private static ProcResult Broken(ProcStatus status) => status == ProcStatus.Exited
        ? ScriptedGit.Exit(128, "", "fatal: boom\n")
        : ScriptedGit.Status(status, "", status == ProcStatus.NotStarted ? "no git here" : null);

    private static string Message(ProcStatus status, string verb) => status switch
    {
        ProcStatus.Exited => $"git {verb} failed (exit 128): fatal: boom",
        ProcStatus.NotStarted => "could not start git: no git here",
        ProcStatus.TimedOut => $"git {verb} timed out after 1 min",
        _ => $"git {verb} was cancelled",
    };

    private static ProcResult? Healthy(string line) => line switch
    {
        "rev-parse HEAD" => ScriptedGit.Exit(0, "aaa\n"),
        "rev-parse refs/heads/main" => ScriptedGit.Exit(0, "bbb\n"),
        "symbolic-ref refs/remotes/origin/HEAD" => ScriptedGit.Exit(128),
        _ => ScriptedGit.Exit(0),
    };

    private static string AwaitingRun(TestEnv env, string current)
    {
        var yaml = Path.Combine(Directory.CreateDirectory(Path.Combine(env.RunsDir, "r1")).FullName, "run.yaml");
        new FileRunStore(env.RunsDir).Save(new RunRecord
        {
            Id = "r1", Workspace = env.Workspace, Status = "awaiting_approval",
            Approval = new ApprovalRecord { Current = current, Candidate = "aaa", TargetBranch = "main", TargetCommit = "bbb" },
        });
        return yaml;
    }

    public static TheoryData<string, string, ProcStatus> ApproveFailures()
    {
        var data = new TheoryData<string, string, ProcStatus>();
        foreach (var (command, verb) in new[] { ("rev-parse HEAD", "rev-parse"), ("status --porcelain", "status"), ("rev-parse refs/heads/main", "rev-parse") })
            foreach (var s in Enum.GetValues<ProcStatus>())
                data.Add(command, verb, s);
        return data;
    }

    [Theory]
    [MemberData(nameof(ApproveFailures))]
    public async Task ApproveAsync_GitFailureRefusesAndLeavesRunAndWorktreeUntouched(string command, string verb, ProcStatus status)
    {
        using var env = new TestEnv();
        var current = Directory.CreateDirectory(Path.Combine(env.Root, "current")).FullName;
        File.WriteAllText(Path.Combine(current, "keep.txt"), "k");
        var yaml = AwaitingRun(env, current);
        var before = File.ReadAllText(yaml);
        var git = new ScriptedGit(a => string.Join(' ', a) == command ? Broken(status) : Healthy(string.Join(' ', a)));
        var runner = new PassRunner();

        var e = await Assert.ThrowsAsync<ApprovalRefusedException>(() =>
            new FlowEngine(runner, runner, TextWriter.Null, git, new FileRunStore(env.RunsDir), new FlowFileLoader(), new RulesEngineRouter(), new FileWorkspaceSnapshots(), new DiskFiles(), new QuestionAnswers()).ApproveAsync("r1", CancellationToken.None));

        Assert.Equal($"cannot approve r1: {Message(status, verb)}", e.Message);
        Assert.Equal(1, e.Code);
        Assert.Equal(before, File.ReadAllText(yaml));
        Assert.Equal("k", File.ReadAllText(Path.Combine(current, "keep.txt")));
        Assert.All(git.Calls, c => Assert.Equal((TimeSpan.FromMinutes(1), CancellationToken.None), (c.Timeout, c.Ct)));
    }

    [Fact]
    public async Task Approve_WhenGitCannotReadTheWorktree_PrintsAnErrorAndExitsOne()
    {
        using var env = new TestEnv();
        var current = Directory.CreateDirectory(Path.Combine(env.Root, "current")).FullName; // not a repository
        AwaitingRun(env, current);

        var (code, _, err) = await env.RunAsync(["approve", "r1", "--runs-dir", env.RunsDir, "--harness", env.Harness]);

        Assert.Equal(1, code);
        Assert.StartsWith("error: cannot approve r1: git rev-parse failed (exit 128): ", err);
    }

    [Fact]
    public async Task Approve_WhenTheWorktreeWasDeleted_PrintsAnErrorAndExitsOne()
    {
        using var env = new TestEnv();
        AwaitingRun(env, Path.Combine(env.Root, "deleted"));

        var (code, _, err) = await env.RunAsync(["approve", "r1", "--runs-dir", env.RunsDir, "--harness", env.Harness]);

        Assert.Equal(1, code);
        Assert.StartsWith("error: cannot approve r1: ", err);
    }

    private static Step Deterministic(string action) => new(action, false, TimeSpan.FromMinutes(5), null, null, null, 0);

    [Theory]
    [InlineData("symbolic-ref refs/remotes/origin/HEAD", "symbolic-ref", ProcStatus.NotStarted)]
    [InlineData("rev-parse HEAD", "rev-parse", ProcStatus.Exited)]
    [InlineData("rev-parse HEAD", "rev-parse", ProcStatus.TimedOut)]
    [InlineData("rev-parse refs/heads/main", "rev-parse", ProcStatus.Exited)]
    public async Task Run_GitFailureWhilePausingForApproval_FailsTheRunWithItsMessage(string command, string verb, ProcStatus status)
    {
        using var env = new TestEnv();
        var git = new ScriptedGit(a => string.Join(' ', a) == command ? Broken(status) : Healthy(string.Join(' ', a)));
        var runner = new PassRunner();

        var result = await new FlowEngine(runner, runner, TextWriter.Null, git, new FileRunStore(env.RunsDir), new FlowFileLoader(), new RulesEngineRouter(), new FileWorkspaceSnapshots(), new DiskFiles(), new QuestionAnswers()).RunAsync(
            new Flow("f", env.FlowFile, [Deterministic("AwaitApproval")]), env.Intent, env.Workspace, CancellationToken.None);

        Assert.Equal(ExecStatus.Failed, result.Status);
        Assert.Equal(Message(status, verb), result.Reason);
        Assert.Equal("failed", env.RunYaml()["status"]);
        Assert.Equal(Message(status, verb), env.RunYaml()["reason"]);
    }

    [Theory]
    [InlineData(ProcStatus.NotStarted)]
    [InlineData(ProcStatus.Exited)]
    public async Task Run_RepairDiffGitFailure_FailsTheRunWithItsMessage(ProcStatus status)
    {
        using var env = new TestEnv();
        var git = new ScriptedGit(a => a[0] == "diff" ? Broken(status) : null);
        var runner = new PassRunner();
        var repair = new Step("/repair", true, TimeSpan.FromMinutes(5), null, null, null, 0, ConfineTo: ["tests/"]);

        var result = await new FlowEngine(runner, runner, TextWriter.Null, git, new FileRunStore(env.RunsDir), new FlowFileLoader(), new RulesEngineRouter(), new FileWorkspaceSnapshots(), new DiskFiles(), new QuestionAnswers()).RunAsync(
            new Flow("f", env.FlowFile, [repair]), env.Intent, env.Workspace, CancellationToken.None);

        Assert.Equal(ExecStatus.Failed, result.Status);
        Assert.Equal(Message(status, "diff"), result.Reason);
        Assert.Equal("failed", env.RunYaml()["status"]);
        var call = Assert.Single(git.Calls);
        Assert.Equal(["diff", "--no-index", "--no-color", "--", "before", "after"], call.Args);
        Assert.Equal(TimeSpan.FromMinutes(1), call.Timeout);
    }
}

/// <summary>The CheckRed example, against real git.</summary>
public class CheckRedUnknownBaseTests
{
    [Fact]
    public async Task UnknownBaseCommit_ReportsGitRevParseFailed()
    {
        using var g = new GitEnv();
        var step = new Step("CheckRed", false, TimeSpan.FromMinutes(5), null, "true", null, 0,
            ExpectedRed: new RedExpectation("A.B", "boom"), RedBaseCommit: new string('1', 40));
        using var journal = new Journal(Path.Combine(g.Root, "journal.jsonl"));
        var ctx = new JobContext(step, "4-job", g.JobDir, g.RunDir, g.Ws, Path.Combine(g.RunDir, "intent.md"),
            Path.Combine(g.JobDir, "changes.md"), journal, new GitCli(), new FileRunStore(g.Root));

        var done = GitEnv.Done(await new DeterministicRunner().RunAsync(ctx, CancellationToken.None));

        Assert.Equal(Outcome.Fail, done.Outcome);
        Assert.StartsWith("git rev-parse failed (exit 128): ", done.Summary);
    }
}
