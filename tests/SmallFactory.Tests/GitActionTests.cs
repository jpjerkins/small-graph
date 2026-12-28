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
