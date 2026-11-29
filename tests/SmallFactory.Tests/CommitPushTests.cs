using System.Diagnostics;

namespace SmallFactory.Tests;

public class CommitPushFlowTests
{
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
    public void NameIsExposed() => Assert.Equal("CommitPush", FlowLoader.CommitPush);

    [Fact]
    public void AcceptedAsDeterministicStepWithFiveMinuteDefault()
    {
        var s = Load("  - action: CommitPush\n").Steps.Single();
        Assert.Equal("CommitPush", s.Action);
        Assert.False(s.Agentic);
        Assert.Equal(TimeSpan.FromMinutes(5), s.Timeout);
    }

    [Fact]
    public void TimeoutMinutesOverridesDefault() =>
        Assert.Equal(TimeSpan.FromMinutes(2), Load("  - action: CommitPush\n    timeout_minutes: 2\n").Steps.Single().Timeout);

    [Theory]
    [InlineData("command: 'true'")]
    [InlineData("coverage_dir: cov")]
    [InlineData("min_line_rate: 0.5")]
    public void CheckTestsKeysAreRejected(string key)
    {
        var m = LoadError("  - action: /write-tests\n  - action: CommitPush\n    " + key + "\n");
        Assert.Contains("step 2", m);
        Assert.Contains("only valid for CheckTests", m);
    }

    [Fact]
    public void UnknownActionErrorListsBothDeterministicActions()
    {
        var m = LoadError("  - action: Whatever\n");
        Assert.Contains("CheckTests", m);
        Assert.Contains("CommitPush", m);
    }
}

public sealed class GitEnv : IDisposable
{
    public const string RunId = "20261128T120000Z-ab12";
    public const string IntentText = "# Intent: `Slug.From`\n\nAdd a public static class `Slug` ...\nSecond line.\n\n## Requirements\n1. x\n";

    public string Root { get; } = Directory.CreateTempSubdirectory("sf-git-").FullName;
    public string Ws => Path.Combine(Root, "ws");
    public string Remote => Path.Combine(Root, "remote.git");
    public string RunDir => Path.Combine(Ws, ".small-graph", "runs", RunId);
    public string JobDir => Path.Combine(RunDir, "jobs", "4-commitpush");

    public GitEnv(bool upstream = true, bool repo = true)
    {
        Directory.CreateDirectory(Ws);
        Directory.CreateDirectory(JobDir);
        File.WriteAllText(Path.Combine(RunDir, "intent.md"), IntentText);
        if (!repo) return;
        if (upstream)
        {
            var seed = Path.Combine(Root, "seed");
            Directory.CreateDirectory(seed);
            Git(seed, "init", "-q", "-b", "main");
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
            Git(Ws, "init", "-q", "-b", "main");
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

    public string Ws_(params string[] a) => Git(Ws, a);
    public string Write(string rel, string text)
    {
        var p = Path.Combine(Ws, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    public async Task<(JobResult R, string Output)> RunAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var step = new Step("CommitPush", false, timeout ?? TimeSpan.FromMinutes(5), null, null, null, 0);
        using var j = new Journal(Path.Combine(Root, "journal.jsonl"));
        var ctx = new JobContext(step, "4-commitpush", JobDir, RunDir, Ws, Path.Combine(RunDir, "intent.md"), Path.Combine(JobDir, "changes.md"), j);
        var r = await new DeterministicRunner().RunAsync(ctx, ct);
        var outp = Path.Combine(JobDir, "command-output.txt");
        return (r, File.Exists(outp) ? File.ReadAllText(outp) : "");
    }

    public void MakeExecutable(string p)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public string Head(string rev = "HEAD") => Git(Ws, "rev-parse", rev).Trim();
    public int Commits() => int.Parse(Git(Ws, "rev-list", "--count", "HEAD").Trim());
    public string[] HeadFiles() => Git(Ws, "show", "--name-status", "--format=", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }

    public static Completed Done(JobResult r) => r.Match(c => c, f => throw new Xunit.Sdk.XunitException("Failed: " + f.Reason), _ => throw new Xunit.Sdk.XunitException("Interrupted"));
}

public class CommitPushRunnerTests
{
    [Fact]
    public async Task CommitsAllChangesAndPushes_PassWithShortHash()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        g.Write("a.txt", "changed\n");
        var before = g.Commits();
        var (r, _) = await g.RunAsync();
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Pass, d.Outcome);
        Assert.Equal(before + 1, g.Commits());
        Assert.Contains(GitEnv.Git(g.Ws, "rev-parse", "--short", "HEAD").Trim(), d.Summary);
        Assert.Equal(g.Head(), GitEnv.Git(g.Remote, "rev-parse", "main").Trim());
        Assert.Contains(g.HeadFiles(), l => l.StartsWith("A") && l.EndsWith("new.txt"));
        Assert.Contains(g.HeadFiles(), l => l.StartsWith("M") && l.EndsWith("a.txt"));
    }

    [Fact]
    public async Task StagesDeletions()
    {
        using var g = new GitEnv();
        File.Delete(Path.Combine(g.Ws, "a.txt"));
        var (r, _) = await g.RunAsync();
        Assert.Equal(Outcome.Pass, GitEnv.Done(r).Outcome);
        Assert.Contains(g.HeadFiles(), l => l.StartsWith("D") && l.EndsWith("a.txt"));
    }

    [Fact]
    public async Task IgnoredFilesAreNotCommitted()
    {
        using var g = new GitEnv();
        g.Write(".gitignore", "*.log\n");
        g.Write("x.log", "l\n");
        await g.RunAsync();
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
        var (r, _) = await g.RunAsync();
        Assert.Equal(Outcome.Pass, GitEnv.Done(r).Outcome);
        var files = g.HeadFiles();
        Assert.Contains(files, l => l.EndsWith("real.txt"));
        Assert.DoesNotContain(files, l => l.Contains(".small-graph"));
        Assert.Equal("", GitEnv.Git(g.Ws, "ls-files", ".small-graph", ".small-graph-coverage").Trim());
    }

    [Fact]
    public async Task GeneratedDirsIgnoredByGitignore_StillCommitsAndPushesOrdinaryChange()
    {
        using var g = new GitEnv();
        g.Write(".gitignore", ".small-graph/\n.small-graph-coverage/\n");
        g.Write("real.txt", "r\n");
        g.Write(".small-graph-coverage/cov.xml", "<x/>");
        g.Write(".small-graph/extra/file.txt", "e\n");
        var before = g.Commits();
        var (r, output) = await g.RunAsync();
        var d = GitEnv.Done(r);
        Assert.True(d.Outcome.Equals(Outcome.Pass), d.Summary + "\n" + output);
        Assert.Equal(before + 1, g.Commits());
        Assert.Equal(g.Head(), GitEnv.Git(g.Remote, "rev-parse", "main").Trim());
        var files = g.HeadFiles();
        Assert.Contains(files, l => l.EndsWith("real.txt"));
        Assert.DoesNotContain(files, l => l.Contains(".small-graph"));
        Assert.Equal("", GitEnv.Git(g.Ws, "ls-files", ".small-graph", ".small-graph-coverage").Trim());
        Assert.Contains("git push", output);
    }

    [Fact]
    public async Task TrackedFilesInGeneratedDirs_UnstagedChangesStayOutOfCommit()
    {
        using var g = new GitEnv();
        g.Write(".small-graph/tracked.txt", "1\n");
        g.Write(".small-graph-coverage/tracked.xml", "<a/>");
        GitEnv.Git(g.Ws, "add", "-f", ".small-graph/tracked.txt", ".small-graph-coverage/tracked.xml");
        GitEnv.Git(g.Ws, "commit", "-q", "-m", "track generated");
        GitEnv.Git(g.Ws, "push", "-q");
        g.Write(".small-graph/tracked.txt", "2\n");
        g.Write(".small-graph-coverage/tracked.xml", "<b/>");
        g.Write("real.txt", "r\n");
        var (r, _) = await g.RunAsync();
        Assert.Equal(Outcome.Pass, GitEnv.Done(r).Outcome);
        var files = g.HeadFiles();
        Assert.Contains(files, l => l.EndsWith("real.txt"));
        Assert.DoesNotContain(files, l => l.Contains(".small-graph"));
    }

    [Fact]
    public async Task StagingFailure_FailsAndSkipsCommitAndPush()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        g.Write(".git/index.lock", "");
        var before = g.Commits();
        var remoteBefore = GitEnv.Git(g.Remote, "rev-parse", "main").Trim();
        var (r, output) = await g.RunAsync();
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("git add failed", d.Summary);
        Assert.DoesNotContain("git commit", output);
        Assert.DoesNotContain("git push", output);
        File.Delete(Path.Combine(g.Ws, ".git", "index.lock"));
        Assert.Equal(before, g.Commits());
        Assert.Equal(remoteBefore, GitEnv.Git(g.Remote, "rev-parse", "main").Trim());
    }

    [Fact]
    public async Task OnlySmallGraphChanges_MeansNothingToCommit()
    {
        using var g = new GitEnv();
        var before = g.Head();
        var (r, _) = await g.RunAsync();
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Pass, d.Outcome);
        Assert.Equal(before, g.Head());
        Assert.Contains("nothing to commit", d.Summary);
    }

    [Fact]
    public async Task CommitMessageFollowsIntentAndRunId()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        await g.RunAsync();
        var msg = GitEnv.Git(g.Ws, "log", "-1", "--format=%B").TrimEnd('\n');
        Assert.Equal("`Slug.From`\n\nAdd a public static class `Slug` ...\nSecond line.\n\nRun: 20261128T120000Z-ab12", msg);
    }

    [Fact]
    public async Task NothingToCommit_StillPushesPreviouslyUnpushedCommits()
    {
        using var g = new GitEnv();
        g.Write("b.txt", "b\n");
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-q", "-m", "local");
        var (r, _) = await g.RunAsync();
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Pass, d.Outcome);
        Assert.Contains("nothing to commit", d.Summary);
        Assert.Equal(g.Head(), GitEnv.Git(g.Remote, "rev-parse", "main").Trim());
    }

    [Fact]
    public async Task PushIsPlainGitPush_RecordedInEvidence()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        var (_, output) = await g.RunAsync();
        Assert.Contains("git push", output);
        foreach (var bad in new[] { "--force", "--set-upstream", "-u ", "origin main" })
            Assert.DoesNotContain(bad, output);
        Assert.Contains("git commit", output);
    }

    [Fact]
    public async Task NoUpstream_CommitMadeButPushFails()
    {
        using var g = new GitEnv(upstream: false);
        g.Write("new.txt", "n\n");
        var before = g.Commits();
        var (r, _) = await g.RunAsync();
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("push", d.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before + 1, g.Commits());
    }

    [Fact]
    public async Task RejectedPush_Fails()
    {
        using var g = new GitEnv();
        var other = Path.Combine(g.Root, "other");
        GitEnv.Git(g.Root, "clone", "-q", g.Remote, other);
        File.WriteAllText(Path.Combine(other, "o.txt"), "o\n");
        GitEnv.Git(other, "add", "-A");
        GitEnv.Git(other, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "o");
        GitEnv.Git(other, "push", "-q");
        g.Write("new.txt", "n\n");
        var (r, _) = await g.RunAsync();
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("push", d.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NotAGitRepository_Fails()
    {
        using var g = new GitEnv(repo: false);
        var (r, _) = await g.RunAsync();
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
        var (r, _) = await g.RunAsync();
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
        var (r, _) = await g.RunAsync();
        var d = GitEnv.Done(r);
        Assert.Equal(Outcome.Fail, d.Outcome);
        Assert.Contains("commit", d.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("push failed", d.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WritesResultMdAndCommandOutput()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        var (r, output) = await g.RunAsync();
        Assert.NotEqual("", output);
        var md = File.ReadAllText(Path.Combine(g.JobDir, "result.md"));
        Assert.StartsWith("# CommitPush", md);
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
        var (r, _) = await g.RunAsync(TimeSpan.FromMilliseconds(500));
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
        var (r, _) = await g.RunAsync(ct: cts.Token);
        Assert.True(r.IsT2);
        Assert.Contains("Execution status: interrupted", File.ReadAllText(Path.Combine(g.JobDir, "result.md")));
    }
}

public class CommitPushDocsTests
{
    [Fact]
    public void CliDocsDescribeCommitPush()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d.FullName, "SmallFactory.slnx"))) d = d.Parent!;
        var t = File.ReadAllText(Path.Combine(d.FullName, "docs/cli.md"));
        Assert.Contains("CommitPush", t);
        Assert.Contains("git push", t);
        Assert.Contains("Run: <run id>", t);
        Assert.Contains(".small-graph-coverage", t);
        Assert.Contains("clean", t);
    }
}
