using System.Diagnostics;

namespace SmallFactory.Tests;

/// <summary>The five git Actions are run by launching `small-graph-git`; a fake one stands in here.</summary>
public class GitProviderRunnerTests
{
    public static readonly TheoryData<string, string> Actions = new()
    {
        { "Commit", "commit" }, { "Push", "push" }, { "MoveToWorktree", "move-to-worktree" },
        { "MergeToMain", "merge-to-main" }, { "CleanUpWorktree", "clean-up-worktree" },
    };

    private sealed record Ran(JobResult R, string Output, string Result);

    private static string Report(string outcome, string summary, int exit) =>
        $$"""printf '%s' '{"outcome":"{{outcome}}","summary":"{{summary}}"}' > "$SMALL_GRAPH_REPORT"; exit {{exit}}""";

    /// <summary>Runs one Step with <paramref name="fake"/> as the only provider on PATH (none when null).</summary>
    private static async Task<Ran> RunAsync(GitEnv g, string? fake, string action = "Commit", string? id = null,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var bin = Directory.CreateDirectory(Path.Combine(g.Root, "bin")).FullName;
        if (fake is not null)
        {
            var file = Path.Combine(bin, "small-graph-git");
            File.WriteAllText(file, "#!/bin/sh\n" + fake + "\n");
            g.MakeExecutable(file);
        }
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fake is null ? bin : bin + Path.PathSeparator + path);
            var step = new Step(action, false, timeout ?? TimeSpan.FromMinutes(5), null, null, null, 0, Id: id);
            using var journal = new Journal(Path.Combine(g.Root, "journal.jsonl"));
            var ctx = new JobContext(step, "4-job", g.JobDir, g.RunDir, g.Ws, Path.Combine(g.RunDir, "intent.md"),
                Path.Combine(g.JobDir, "changes.md"), journal, new GitCli(), new FileRunStore(g.Root));
            var r = await new DeterministicRunner().RunAsync(ctx, ct);
            string Read(string name) => File.Exists(Path.Combine(g.JobDir, name)) ? File.ReadAllText(Path.Combine(g.JobDir, name)) : "";
            return new Ran(r, Read("command-output.txt"), Read("result.md"));
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task LaunchesTheProviderFromPathWithItsSubcommandAndInputs(string action, string command)
    {
        using var g = new GitEnv(repo: false);
        var fake = """
            echo "args=$*"
            echo "cwd=$(pwd -P)"
            echo "start=$SMALL_GRAPH_START_FOLDER"
            echo "run=$SMALL_GRAPH_RUN_ID"
            echo "label=$SMALL_GRAPH_WITH_LABEL"
            echo "intent=$(head -n 1 "$SMALL_GRAPH_INTENT")"
            echo on-stderr >&2
            """ + "\n" + Report("done", "from the provider", 0);

        var ran = await RunAsync(g, fake, action, id: "red");

        var done = GitEnv.Done(ran.R);
        Assert.Equal((Outcome.Pass, "from the provider"), (done.Outcome, done.Summary));
        Assert.Contains($"args={command}\n", ran.Output);
        if (action is "Commit" or "Push" or "MoveToWorktree") Assert.Contains($"cwd={g.Ws}\n", ran.Output);
        Assert.Contains($"start={g.Ws}\n", ran.Output);
        Assert.Contains($"run={GitEnv.RunId}\n", ran.Output);
        Assert.Contains("label=red\n", ran.Output);
        Assert.Contains("intent=# Intent: `Slug.From`\n", ran.Output);
        Assert.Contains("on-stderr", ran.Output);
        Assert.Equal($"# {action}\n\n- Outcome: pass\n- Summary: from the provider\n", ran.Result);
    }

    [Fact]
    public async Task StepWithoutId_PassesNoLabel()
    {
        using var g = new GitEnv(repo: false);
        var ran = await RunAsync(g, "echo \"label=[$SMALL_GRAPH_WITH_LABEL]\"\n" + Report("committed", "ok", 0));
        Assert.Contains("label=[]", ran.Output);
    }

    [Fact]
    public async Task ExitOneWithAReport_IsAFailWithItsSummary()
    {
        using var g = new GitEnv(repo: false);
        var ran = await RunAsync(g, Report("merge-conflict", "it clashed", 1), "MergeToMain");
        var done = GitEnv.Done(ran.R);
        Assert.Equal((Outcome.Fail, "it clashed"), (done.Outcome, done.Summary));
        Assert.Equal("# MergeToMain\n\n- Outcome: fail\n- Summary: it clashed\n", ran.Result);
    }

    public static readonly TheoryData<string> Broken = new()
    {
        "exit 0",
        "exit 1",
        "exit 2",
        "echo 'not json' > \"$SMALL_GRAPH_REPORT\"; exit 0",
        "echo '{}' > \"$SMALL_GRAPH_REPORT\"; exit 1",
        Report("committed", "ok", 3),
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task AnythingElse_IsARunnerFailureWithTheStderrTail(string end)
    {
        using var g = new GitEnv(repo: false);
        var ran = await RunAsync(g, "echo on-stdout\nhead -c 5000 /dev/zero | tr '\\0' x >&2\necho LAST-WORDS >&2\n" + end);
        Assert.True(ran.R.IsT1, ran.Result);
        Assert.Contains("LAST-WORDS", ran.R.AsT1.Reason);
        Assert.True(ran.R.AsT1.Reason.Length < 2000, "only the tail of stderr belongs in the reason");
        Assert.Contains("on-stdout", ran.Output);
        Assert.Contains("Execution status: failed", ran.Result);
    }

    [Fact]
    public async Task ProviderNotFound_NamesItAndTheInstallScript()
    {
        using var g = new GitEnv(repo: false);
        var ran = await RunAsync(g, null, "Push");
        Assert.True(ran.R.IsT1, ran.Result);
        Assert.Contains("small-graph-git", ran.R.AsT1.Reason);
        Assert.Contains("scripts/install.sh", ran.R.AsT1.Reason);
    }

    private static string Hang(GitEnv g) => $"echo started\nsleep 30 &\necho $! > '{Path.Combine(g.Root, "child.pid")}'\nwait";

    private static async Task AssertChildStopped(GitEnv g)
    {
        var pid = int.Parse(File.ReadAllText(Path.Combine(g.Root, "child.pid")).Trim());
        for (var i = 0; i < 50 && ScriptEnv.IsAlive(pid); i++) await Task.Delay(100);
        Assert.False(ScriptEnv.IsAlive(pid), "the provider's child is still running");
    }

    [Fact]
    public async Task Timeout_StopsTheProviderAndItsChildren()
    {
        using var g = new GitEnv(repo: false);
        var clock = Stopwatch.StartNew();
        var ran = await RunAsync(g, Hang(g), timeout: TimeSpan.FromSeconds(1));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
        Assert.True(ran.R.IsT1, ran.Result);
        Assert.StartsWith("timed out after ", ran.R.AsT1.Reason);
        Assert.Contains("Execution status: failed", ran.Result);
        Assert.Contains("started", ran.Output);
        await AssertChildStopped(g);
    }

    [Fact]
    public async Task Cancellation_StopsTheProviderAndItsChildren()
    {
        using var g = new GitEnv(repo: false);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var ran = await RunAsync(g, Hang(g), ct: cts.Token);
        Assert.True(ran.R.IsT2, ran.Result);
        Assert.Contains("Execution status: interrupted", ran.Result);
        await AssertChildStopped(g);
    }

    [Fact]
    public async Task Run_PassesStartFolderAndWorktreeToTheBuiltProvider()
    {
        using var g = new GitRunEnv();
        g.Flow("MoveToWorktree", "/write-tests", "Commit", "MergeToMain", "Push", "CleanUpWorktree");
        var path = Environment.GetEnvironmentVariable("PATH")!;
        var real = path.Split(Path.PathSeparator).Select(d => Path.Combine(d, "small-graph-git")).FirstOrDefault(File.Exists);
        Assert.True(real is not null, "the built small-graph-git is not on PATH");
        var bin = Path.GetDirectoryName(g.Env.Script("small-graph-git",
            $"echo \"seen $1 cwd=$(pwd -P) start=$SMALL_GRAPH_START_FOLDER\"\nexec '{real}' \"$@\""))!;
        (int Code, string Out, string Err) run;
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + path);
            run = await g.Env.RunAsync();
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }

        Assert.True(run.Code == 0, run.Out + run.Err);
        var commit = g.JobFile("3-commit", "command-output.txt");
        Assert.Contains($"seen commit cwd={g.Worktree} start={g.Ws}", commit);
        Assert.Contains("$ git commit", commit);
        Assert.Contains($"start={g.Ws}", g.JobFile("4-mergetomain", "command-output.txt"));
        Assert.Contains($"start={g.Ws}", g.JobFile("6-cleanupworktree", "command-output.txt"));
        Assert.Equal(g.Head(), GitEnv.Git(g.Remote, "rev-parse", "main").Trim());
    }

    [Theory]
    [InlineData("GitActions")]
    [InlineData("WorktreeActions")]
    public void BuiltInVersionsAreDeleted(string type) => Assert.Null(typeof(Cli).Assembly.GetType("SmallFactory." + type));
}
