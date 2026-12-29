using System.Reflection;
using SmallFactory;

namespace SmallFactory.Tests;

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

    private static IEnumerable<string> Methods(Type t) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(m => m.Name);

    [Theory]
    [InlineData("GitOut")]
    [InlineData("DefaultBranch")]
    [InlineData("DiffTrees")]
    public void FlowEngineNoLongerHas(string method) => Assert.DoesNotContain(method, Methods(typeof(FlowEngine)));
}
