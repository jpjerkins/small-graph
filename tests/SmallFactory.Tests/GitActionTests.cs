using System.Diagnostics;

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

public sealed class GitEnv : IDisposable
{
    public const string RunId = "20261128T120000Z-ab12";
    public const string IntentText = "# Intent: `Slug.From`\n\nAdd a public static class `Slug` ...\nSecond line.\n\n## Requirements\n1. x\n";

    public string Root { get; } = Directory.CreateTempSubdirectory("sf-git-").FullName;
    public string Ws => Path.Combine(Root, "ws");
    public string Remote => Path.Combine(Root, "remote.git");
    public string RunDir => Path.Combine(Ws, ".small-graph", "runs", RunId);
    public string JobDir => Path.Combine(RunDir, "jobs", "4-job");
    public string WorktreePath => Path.Combine(Ws, ".small-graph", "worktrees", RunId);

    public GitEnv(bool upstream = true, bool repo = true, string branch = "main")
    {
        Directory.CreateDirectory(Ws);
        Directory.CreateDirectory(JobDir);
        File.WriteAllText(Path.Combine(RunDir, "intent.md"), IntentText);
        if (!repo) return;
        if (upstream)
        {
            var seed = Path.Combine(Root, "seed");
            Directory.CreateDirectory(seed);
            Git(seed, "init", "-q", "-b", branch);
            File.WriteAllText(Path.Combine(seed, "a.txt"), "a\n");
            Git(seed, "add", "-A");
            Git(seed, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
            Git(Root, "clone", "-q", "--bare", seed, Remote);
            Directory.Delete(Ws, true);
            Git(Root, "clone", "-q", Remote, Ws);
            Directory.CreateDirectory(JobDir);
            File.WriteAllText(Path.Combine(RunDir, "intent.md"), IntentText);
        }
        else
        {
            Git(Root, "init", "-q", "--bare", Remote);
            Git(Ws, "init", "-q", "-b", branch);
            Git(Ws, "remote", "add", "origin", Remote);
            File.WriteAllText(Path.Combine(Ws, "a.txt"), "a\n");
            Git(Ws, "add", "a.txt");
            Git(Ws, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        }
        Git(Ws, "config", "user.name", "t");
        Git(Ws, "config", "user.email", "t@t");
    }

    public static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
        p.WaitForExit();
        return o;
    }

    public string Write(string rel, string text)
    {
        var p = Path.Combine(Ws, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    /// <summary>Runs one deterministic Action directly, with the workspace <see cref="Ws"/> as the current workspace.</summary>
    public async Task<(JobResult R, string Output)> RunAsync(string action, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var step = new Step(action, false, timeout ?? TimeSpan.FromMinutes(5), null, null, null, 0);
        using var j = new Journal(Path.Combine(Root, "journal.jsonl"));
        var ctx = new JobContext(step, "4-job", JobDir, RunDir, Ws, Path.Combine(RunDir, "intent.md"), Path.Combine(JobDir, "changes.md"), j, new GitCli(), new FileRunStore(Root));
        var r = await new DeterministicRunner().RunAsync(ctx, ct);
        var outp = Path.Combine(JobDir, "command-output.txt");
        return (r, File.Exists(outp) ? File.ReadAllText(outp) : "");
    }

    public void MakeExecutable(string p)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public string Head(string rev = "HEAD") => Git(Ws, "rev-parse", rev).Trim();
    public string RemoteHead(string branch = "main") => Git(Remote, "rev-parse", branch).Trim();
    public int Commits() => int.Parse(Git(Ws, "rev-list", "--count", "HEAD").Trim());
    public string[] HeadFiles() => Git(Ws, "show", "--name-status", "--format=", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    public bool BranchExists(string name) => Git(Ws, "branch", "--list", name).Trim() != "";

    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }

    public static Completed Done(JobResult r) => r.Match(
        c => c,
        f => throw new Xunit.Sdk.XunitException("Failed: " + f.Reason),
        _ => throw new Xunit.Sdk.XunitException("Interrupted"),
        _ => throw new Xunit.Sdk.XunitException("AwaitingAnswers"));
}

public class CommitRunnerTests
{
    private static Task<(JobResult R, string Output)> Commit(GitEnv g, TimeSpan? timeout = null, CancellationToken ct = default) =>
        g.RunAsync("Commit", timeout, ct);

    [Fact]
    public async Task CommitsAllChanges_PassWithShortHash_AndDoesNotPush()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        g.Write("a.txt", "changed\n");
        var before = g.Commits();
        var remoteBefore = g.RemoteHead();
        var (r, output) = await Commit(g);
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Pass, d.Outcome);
        Assert.Equal(before + 1, g.Commits());
        Assert.Equal($"committed {GitEnv.Git(g.Ws, "rev-parse", "--short", "HEAD").Trim()}", d.Summary);
        Assert.Contains(g.HeadFiles(), l => l.StartsWith("A") && l.EndsWith("new.txt"));
        Assert.Contains(g.HeadFiles(), l => l.StartsWith("M") && l.EndsWith("a.txt"));
        Assert.Equal(remoteBefore, g.RemoteHead());
        Assert.DoesNotContain("$ git push", output);
        Assert.Contains("git commit", output);
    }

    [Fact]
    public async Task StagesDeletions()
    {
        using var g = new GitEnv();
        File.Delete(Path.Combine(g.Ws, "a.txt"));
        var (r, _) = await Commit(g);
        Assert.Equal(Outcome.Pass, GitEnv.Done(r).Outcome);
        Assert.Contains(g.HeadFiles(), l => l.StartsWith("D") && l.EndsWith("a.txt"));
    }

    [Fact]
    public async Task IgnoredFilesAreNotCommitted()
    {
        using var g = new GitEnv();
        g.Write(".gitignore", "*.log\n");
        g.Write("x.log", "l\n");
        await Commit(g);
        Assert.DoesNotContain(g.HeadFiles(), l => l.EndsWith("x.log"));
        Assert.Contains(g.HeadFiles(), l => l.EndsWith(".gitignore"));
    }

    [Fact]
    public async Task SmallGraphAndCoverageDirsAreNeverCommitted_EvenWhenNotIgnored()
    {
        using var g = new GitEnv();
        g.Write("real.txt", "r\n");
        g.Write(".small-graph-coverage/cov.xml", "<x/>");
        g.Write(".small-graph/extra/file.txt", "e\n");
        var (r, _) = await Commit(g);
        Assert.Equal(Outcome.Pass, GitEnv.Done(r).Outcome);
        var files = g.HeadFiles();
        Assert.Contains(files, l => l.EndsWith("real.txt"));
        Assert.DoesNotContain(files, l => l.Contains(".small-graph"));
        Assert.Equal("", GitEnv.Git(g.Ws, "ls-files", ".small-graph", ".small-graph-coverage").Trim());
    }

    [Fact]
    public async Task GeneratedDirsIgnoredByGitignore_StillCommitsOrdinaryChange()
    {
        using var g = new GitEnv();
        g.Write(".gitignore", ".small-graph/\n.small-graph-coverage/\n");
        g.Write("real.txt", "r\n");
        g.Write(".small-graph-coverage/cov.xml", "<x/>");
        g.Write(".small-graph/extra/file.txt", "e\n");
        var before = g.Commits();
        var (r, output) = await Commit(g);
        var d = GitEnv.Done(r);
        Assert.True(d.Outcome.Equals(Outcome.Pass), d.Summary + "\n" + output);
        Assert.Equal(before + 1, g.Commits());
        var files = g.HeadFiles();
        Assert.Contains(files, l => l.EndsWith("real.txt"));
        Assert.DoesNotContain(files, l => l.Contains(".small-graph"));
        Assert.Equal("", GitEnv.Git(g.Ws, "ls-files", ".small-graph", ".small-graph-coverage").Trim());
    }

    [Fact]
    public async Task TrackedFilesInGeneratedDirs_UnstagedChangesStayOutOfCommit()
    {
        using var g = new GitEnv();
        g.Write(".small-graph/tracked.txt", "1\n");
        g.Write(".small-graph-coverage/tracked.xml", "<a/>");
        GitEnv.Git(g.Ws, "add", "-f", ".small-graph/tracked.txt", ".small-graph-coverage/tracked.xml");
        GitEnv.Git(g.Ws, "commit", "-q", "-m", "track generated");
        g.Write(".small-graph/tracked.txt", "2\n");
        g.Write(".small-graph-coverage/tracked.xml", "<b/>");
        g.Write("real.txt", "r\n");
        var (r, _) = await Commit(g);
        Assert.Equal(Outcome.Pass, GitEnv.Done(r).Outcome);
        var files = g.HeadFiles();
        Assert.Contains(files, l => l.EndsWith("real.txt"));
        Assert.DoesNotContain(files, l => l.Contains(".small-graph"));
    }

    [Fact]
    public async Task StagingFailure_FailsAndSkipsCommit()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        g.Write(".git/index.lock", "");
        var before = g.Commits();
        var (r, output) = await Commit(g);
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("git add failed", d.Summary);
        Assert.DoesNotContain("$ git commit", output);
        File.Delete(Path.Combine(g.Ws, ".git", "index.lock"));
        Assert.Equal(before, g.Commits());
    }

    [Fact]
    public async Task OnlySmallGraphChanges_MeansNothingToCommit()
    {
        using var g = new GitEnv();
        var before = g.Head();
        var (r, _) = await Commit(g);
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Pass, d.Outcome);
        Assert.Equal(before, g.Head());
        Assert.Equal("nothing to commit", d.Summary);
    }

    [Fact]
    public async Task CommitMessageFollowsIntentAndRunId()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        await Commit(g);
        var msg = GitEnv.Git(g.Ws, "log", "-1", "--format=%B").TrimEnd('\n');
        Assert.Equal("`Slug.From`\n\nAdd a public static class `Slug` ...\nSecond line.\n\nRun: 20261128T120000Z-ab12", msg);
    }

    [Fact]
    public async Task NoUpstream_StillPasses_BecauseCommitDoesNotPush()
    {
        using var g = new GitEnv(upstream: false);
        g.Write("new.txt", "n\n");
        var before = g.Commits();
        var (r, output) = await Commit(g);
        var d = GitEnv.Done(r);
        Assert.True(d.Outcome == Outcome.Pass, d.Summary + "\n" + output);
        Assert.Equal(before + 1, g.Commits());
    }

    [Fact]
    public async Task NotAGitRepository_Fails()
    {
        using var g = new GitEnv(repo: false);
        var (r, _) = await Commit(g);
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("not a git repository", d.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Add a thing\n\n## Requirements\n")]
    [InlineData("")]
    public async Task IntentWithoutTitleLine_Fails(string text)
    {
        using var g = new GitEnv();
        File.WriteAllText(Path.Combine(g.RunDir, "intent.md"), text);
        g.Write("new.txt", "n\n");
        var before = g.Commits();
        var (r, _) = await Commit(g);
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("# Intent", d.Summary);
        Assert.Equal(before, g.Commits());
    }

    [Fact]
    public async Task CommitFailure_Fails()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        var hook = g.Write(".git/hooks/pre-commit", "#!/bin/sh\nexit 1\n");
        g.MakeExecutable(hook);
        var (r, _) = await Commit(g);
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("commit failed", d.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WritesResultMdAndCommandOutput()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        var (r, output) = await Commit(g);
        Assert.Contains("$ git add", output);
        var md = File.ReadAllText(Path.Combine(g.JobDir, "result.md"));
        Assert.StartsWith("# Commit\n", md);
        Assert.Contains("- Outcome: pass", md);
        Assert.Contains(GitEnv.Done(r).Summary, md);
    }

    [Fact]
    public async Task Timeout_ReportsFailedExecutionStatus()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        var hook = g.Write(".git/hooks/pre-commit", "#!/bin/sh\nsleep 30\n");
        g.MakeExecutable(hook);
        var (r, _) = await Commit(g, TimeSpan.FromMilliseconds(500));
        Assert.True(r.IsT1);
        Assert.Contains("timed out", r.AsT1.Reason);
        Assert.Contains("Execution status: failed", File.ReadAllText(Path.Combine(g.JobDir, "result.md")));
    }

    [Fact]
    public async Task Cancellation_ReportsInterrupted()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        var hook = g.Write(".git/hooks/pre-commit", "#!/bin/sh\nsleep 30\n");
        g.MakeExecutable(hook);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var (r, _) = await Commit(g, ct: cts.Token);
        Assert.True(r.IsT2);
        Assert.Contains("Execution status: interrupted", File.ReadAllText(Path.Combine(g.JobDir, "result.md")));
    }
}

public class PushRunnerTests
{
    private static Task<(JobResult R, string Output)> Push(GitEnv g) => g.RunAsync("Push");

    [Fact]
    public async Task PushesUnpushedCommits_Pass()
    {
        using var g = new GitEnv();
        g.Write("b.txt", "b\n");
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-q", "-m", "local");
        var (r, output) = await Push(g);
        Assert.True(GitEnv.Done(r).Outcome == Outcome.Pass, GitEnv.Done(r).Summary + "\n" + output);
        Assert.Equal(g.Head(), g.RemoteHead());
    }

    [Fact]
    public async Task IsPlainGitPush_AndDoesNotStageOrCommit()
    {
        using var g = new GitEnv();
        g.Write("uncommitted.txt", "u\n");
        var before = g.Head();
        var (_, output) = await Push(g);
        Assert.Contains("$ git push", output);
        foreach (var bad in new[] { "--force", "--set-upstream", "-u ", "origin main", "git add", "git commit" })
            Assert.DoesNotContain(bad, output);
        Assert.Equal(before, g.Head());
        Assert.Contains("uncommitted.txt", GitEnv.Git(g.Ws, "status", "--porcelain"));
    }

    [Fact]
    public async Task NoUpstream_FailsWithPushFailedAndGitOutputTail()
    {
        using var g = new GitEnv(upstream: false);
        var (r, _) = await Push(g);
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("push failed", d.Summary);
        Assert.Contains("upstream", d.Summary);
    }

    [Fact]
    public async Task RejectedPush_FailsWithPushFailedAndGitOutputTail()
    {
        using var g = new GitEnv();
        var other = Path.Combine(g.Root, "other");
        GitEnv.Git(g.Root, "clone", "-q", g.Remote, other);
        File.WriteAllText(Path.Combine(other, "o.txt"), "o\n");
        GitEnv.Git(other, "add", "-A");
        GitEnv.Git(other, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "o");
        GitEnv.Git(other, "push", "-q");
        g.Write("b.txt", "b\n");
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-q", "-m", "local");
        var (r, _) = await Push(g);
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("push failed", d.Summary);
        Assert.Contains("rejected", d.Summary);
    }

    [Fact]
    public async Task NotAGitRepository_FailsWithPushFailed()
    {
        using var g = new GitEnv(repo: false);
        var (r, _) = await Push(g);
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("push failed", d.Summary);
        Assert.Contains("not a git repository", d.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WritesResultMdAndCommandOutput()
    {
        using var g = new GitEnv();
        var (r, output) = await Push(g);
        Assert.Contains("$ git push", output);
        var md = File.ReadAllText(Path.Combine(g.JobDir, "result.md"));
        Assert.StartsWith("# Push\n", md);
        Assert.Contains(GitEnv.Done(r).Summary, md);
    }
}

public class MoveToWorktreeRunnerTests
{
    private static Task<(JobResult R, string Output)> Move(GitEnv g) => g.RunAsync("MoveToWorktree");

    [Fact]
    public async Task CreatesRunIdBranchInWorktreeUnderSmallGraph_Pass()
    {
        using var g = new GitEnv();
        var (r, output) = await Move(g);
        var d = GitEnv.Done(r);
        Assert.True(d.Outcome == Outcome.Pass, d.Summary + "\n" + output);
        Assert.Contains(GitEnv.RunId, d.Summary);
        Assert.Contains(g.WorktreePath, d.Summary);
        Assert.True(Directory.Exists(g.WorktreePath));
        Assert.True(g.BranchExists(GitEnv.RunId));
        Assert.Equal(GitEnv.RunId, GitEnv.Git(g.WorktreePath, "rev-parse", "--abbrev-ref", "HEAD").Trim());
        Assert.Equal(g.Head("main"), g.Head(GitEnv.RunId));
        Assert.True(File.Exists(Path.Combine(g.WorktreePath, "a.txt")));
    }

    [Fact]
    public async Task BranchesOffLocalDefaultBranchNamedByOriginHead()
    {
        using var g = new GitEnv(branch: "trunk");
        Assert.Equal("refs/remotes/origin/trunk", GitEnv.Git(g.Ws, "symbolic-ref", "refs/remotes/origin/HEAD").Trim());
        g.Write("local.txt", "l\n");
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-q", "-m", "local trunk commit");
        var trunk = g.Head("trunk");
        GitEnv.Git(g.Ws, "checkout", "-q", "-b", "feature");
        g.Write("f.txt", "f\n");
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-q", "-m", "feature commit");

        var (r, output) = await Move(g);
        Assert.True(GitEnv.Done(r).Outcome == Outcome.Pass, GitEnv.Done(r).Summary + "\n" + output);
        Assert.Equal(trunk, g.Head(GitEnv.RunId));
    }

    [Fact]
    public async Task WithoutOriginHead_BranchesOffMain()
    {
        using var g = new GitEnv(upstream: false);
        var main = g.Head("main");
        GitEnv.Git(g.Ws, "checkout", "-q", "-b", "other");
        g.Write("o.txt", "o\n");
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-q", "-m", "other commit");

        var (r, output) = await Move(g);
        Assert.True(GitEnv.Done(r).Outcome == Outcome.Pass, GitEnv.Done(r).Summary + "\n" + output);
        Assert.Equal(main, g.Head(GitEnv.RunId));
    }

    [Fact]
    public async Task NotAGitRepository_FailsAndCreatesNoWorktree()
    {
        using var g = new GitEnv(repo: false);
        var (r, _) = await Move(g);
        Assert.Equal(Outcome.Fail, GitEnv.Done(r).Outcome);
        Assert.False(Directory.Exists(g.WorktreePath));
    }

    [Fact]
    public async Task BranchAlreadyExists_FailsAndCreatesNoWorktree()
    {
        using var g = new GitEnv();
        g.Write("x.txt", "x\n");
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-q", "-m", "x");
        GitEnv.Git(g.Ws, "branch", GitEnv.RunId, "HEAD~1");
        var branchBefore = g.Head(GitEnv.RunId);
        var (r, _) = await Move(g);
        Assert.Equal(Outcome.Fail, GitEnv.Done(r).Outcome);
        Assert.False(Directory.Exists(g.WorktreePath));
        Assert.Equal(branchBefore, g.Head(GitEnv.RunId));
        Assert.Single(GitEnv.Git(g.Ws, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task WorktreePathAlreadyExists_FailsAndCreatesNoBranch()
    {
        using var g = new GitEnv();
        Directory.CreateDirectory(g.WorktreePath);
        var (r, _) = await Move(g);
        Assert.Equal(Outcome.Fail, GitEnv.Done(r).Outcome);
        Assert.False(g.BranchExists(GitEnv.RunId));
        Assert.Single(GitEnv.Git(g.Ws, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Empty(Directory.EnumerateFileSystemEntries(g.WorktreePath));
    }

    [Fact]
    public async Task WritesResultMdAndCommandOutput()
    {
        using var g = new GitEnv();
        var (r, output) = await Move(g);
        Assert.Contains("$ git ", output);
        Assert.Contains("worktree", output);
        var md = File.ReadAllText(Path.Combine(g.JobDir, "result.md"));
        Assert.StartsWith("# MoveToWorktree\n", md);
        Assert.Contains(GitEnv.Done(r).Summary, md);
    }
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
