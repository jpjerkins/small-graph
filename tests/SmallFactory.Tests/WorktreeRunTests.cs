using System.Text.RegularExpressions;

namespace SmallFactory.Tests;

/// <summary>A <see cref="TestEnv"/> whose workspace is a clone of a bare remote, for Runs that use the git Actions.</summary>
public sealed class GitRunEnv : IDisposable
{
    public TestEnv Env { get; } = new();
    public string Ws => Env.Workspace;
    public string Remote => Path.Combine(Env.Root, "remote.git");
    public string InitialHead { get; }

    public GitRunEnv()
    {
        var seed = Path.Combine(Env.Root, "seed");
        Directory.CreateDirectory(seed);
        GitEnv.Git(seed, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(seed, "a.txt"), "a\n");
        File.WriteAllText(Path.Combine(seed, ".gitignore"), ".small-graph/\ncov/\n");
        GitEnv.Git(seed, "add", "-A");
        GitEnv.Git(seed, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        GitEnv.Git(Env.Root, "clone", "-q", "--bare", seed, Remote);
        Directory.Delete(Ws, true);
        GitEnv.Git(Env.Root, "clone", "-q", Remote, Ws);
        GitEnv.Git(Ws, "config", "user.name", "t");
        GitEnv.Git(Ws, "config", "user.email", "t@t");
        File.WriteAllText(Env.Intent, "# Intent: Add prompt files\n\nThe agent writes a file.\n\n## Requirements\n1. x\n");
        InitialHead = Head();
    }

    public void Flow(params string[] actions) =>
        Env.WriteFlow("name: wt\nsteps:\n" + string.Concat(actions.Select(a => $"  - action: {a}\n")));

    /// <summary>Fake harness that runs <paramref name="shell"/> first, then behaves like the standard fake (writes a prompt file in $PWD, passes).</summary>
    public void Harness(string shell) => Env.Harness = Env.Script("git-harness.sh", shell + "\n" + TestEnv.HarnessBody(TestEnv.Success));

    public string RunId => (string)Env.RunYaml()["id"];
    public string Worktree => Path.Combine(Ws, ".small-graph", "worktrees", RunId);
    public string WorktreesGlob => $"\"{Ws}\"/.small-graph/worktrees/*";
    public string Head(string rev = "HEAD") => GitEnv.Git(Ws, "rev-parse", rev).Trim();
    public bool BranchExists(string name) => GitEnv.Git(Ws, "branch", "--list", name).Trim() != "";
    public string JobFile(string job, string file) => File.ReadAllText(Path.Combine(Env.RunDir, "jobs", job, file));
    public static string[] Prompts(string dir) => Directory.GetFiles(dir, "prompt-*.txt");

    public void Dispose() => Env.Dispose();
}

public class WorktreeRunTests
{
    /// <summary>The `$ git ...` lines of command-output.txt (git's own hints mention --force and -D).</summary>
    public static IEnumerable<string> CommandLines(string output) => output.Split('\n').Where(l => l.StartsWith("$ git"));

    [Fact]
    public async Task JobsRunInWorktreeAfterMoveToWorktree_AndInOriginalAfterMergeToMain()
    {
        using var g = new GitRunEnv();
        var env = g.Env;
        env.CheckScript(0.9);
        File.WriteAllText(Path.Combine(g.Ws, "local.txt"), "uncommitted in original\n");
        env.WriteFlow($"""
            name: wt
            steps:
              - action: MoveToWorktree
              - action: /write-tests
              - action: CheckTests
                command: sh {Path.Combine(env.Root, "check.sh")}
                coverage_dir: cov
                min_line_rate: 0.5
              - action: Commit
              - action: MergeToMain
              - action: /verify

            """);

        var (code, stdout, stderr) = await env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        var wt = g.Worktree;
        Assert.True(Directory.Exists(wt));

        // agentic Job in the worktree: cwd and the prompt's Workspace line
        Assert.Contains($"- Workspace (your working directory): `{wt}`", g.JobFile("2-write-tests", "prompt.md"));
        Assert.Single(GitRunEnv.Prompts(wt));
        Assert.False(File.Exists(Path.Combine(wt, "local.txt")));

        // deterministic Job in the worktree
        Assert.True(File.Exists(Path.Combine(wt, "cov", "a", "coverage.cobertura.xml")));
        Assert.False(Directory.Exists(Path.Combine(g.Ws, "cov")));

        // after MergeToMain: back in the original workspace
        Assert.Contains($"- Workspace (your working directory): `{g.Ws}`", g.JobFile("6-verify", "prompt.md"));
        Assert.Equal(2, GitRunEnv.Prompts(g.Ws).Length); // the merged one from /write-tests plus /verify's own
        Assert.Single(GitRunEnv.Prompts(wt));
    }

    [Fact]
    public async Task ChangesMd_DescribesTheCurrentWorkspace()
    {
        using var g = new GitRunEnv();
        File.WriteAllText(Path.Combine(g.Ws, "local.txt"), "uncommitted in original\n");
        g.Flow("MoveToWorktree", "/write-tests", "Commit", "MergeToMain", "/verify");

        var (code, stdout, stderr) = await g.Env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        // in the worktree: changes since the worktree was created (local.txt was never there, so it is not "deleted")
        var inWt = g.JobFile("2-write-tests", "changes.md");
        Assert.Contains("## Added (1)", inWt);
        Assert.Contains("prompt-", inWt);
        Assert.Contains("## Deleted (0)", inWt);
        Assert.DoesNotContain("local.txt", inWt);
        // back in the original: changes since Run start (merged prompt file + /verify's own prompt file)
        var back = g.JobFile("5-verify", "changes.md");
        Assert.Contains("## Added (2)", back);
        Assert.Contains("## Modified (0)", back);
        Assert.Contains("## Deleted (0)", back);
        Assert.DoesNotContain("local.txt", back);
    }

    [Fact]
    public async Task RunYaml_KeepsWorkspaceAndGainsAbsoluteWorktree()
    {
        using var g = new GitRunEnv();
        g.Flow("MoveToWorktree", "/write-tests");

        var (code, stdout, stderr) = await g.Env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        var run = g.Env.RunYaml();
        Assert.Equal(g.Ws, run["workspace"]);
        Assert.Equal(g.Worktree, run["worktree"]);
        Assert.True(Path.IsPathRooted((string)run["worktree"]));
    }

    [Fact]
    public async Task RunWithoutMoveToWorktree_WritesNoWorktreeKey()
    {
        using var env = new TestEnv();
        env.CheckScript(0.9);
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(0, code);
        Assert.Equal(["ended", "flow", "id", "intent", "jobs", "outcome", "started", "status", "workspace"], env.RunYaml().Keys.Order());
    }

    [Fact]
    public async Task MoveToWorktreeThroughEngine_WritesEvidence()
    {
        using var g = new GitRunEnv();
        g.Flow("MoveToWorktree");
        var (code, stdout, stderr) = await g.Env.RunAsync();
        Assert.True(code == 0, stdout + stderr);
        Assert.StartsWith("# MoveToWorktree\n", g.JobFile("1-movetoworktree", "result.md"));
        Assert.Contains("worktree", g.JobFile("1-movetoworktree", "command-output.txt"));
        Assert.True(g.BranchExists(g.RunId));
        Assert.Equal(g.RunId, GitEnv.Git(g.Worktree, "rev-parse", "--abbrev-ref", "HEAD").Trim());
    }

    [Fact]
    public async Task MergeToMain_MergesWorktreeCommitsWithMergeCommit()
    {
        using var g = new GitRunEnv();
        g.Flow("MoveToWorktree", "/write-tests", "Commit", "MergeToMain");

        var (code, stdout, stderr) = await g.Env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        var id = g.RunId;
        Assert.Equal("main", GitEnv.Git(g.Ws, "rev-parse", "--abbrev-ref", "HEAD").Trim());
        Assert.Equal(3, GitEnv.Git(g.Ws, "rev-list", "--parents", "-n", "1", "HEAD").Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(g.Head(id), g.Head("HEAD^2"));
        Assert.Contains("prompt-", GitEnv.Git(g.Ws, "ls-tree", "--name-only", "HEAD"));
        Assert.Contains($"git merge --no-ff --no-edit {id}", g.JobFile("4-mergetomain", "command-output.txt"));
        Assert.StartsWith("# MergeToMain\n", g.JobFile("4-mergetomain", "result.md"));
    }

    [Fact]
    public async Task MergeToMain_AlreadyUpToDate_Passes()
    {
        using var g = new GitRunEnv();
        g.Flow("MoveToWorktree", "MergeToMain");
        var (code, stdout, stderr) = await g.Env.RunAsync();
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("pass", g.Env.Jobs()[1]["outcome"]);
    }

    [Fact]
    public async Task MergeToMain_OriginalNotOnDefaultBranch_FailsWithoutMerging()
    {
        using var g = new GitRunEnv();
        g.Harness($"git -C \"{g.Ws}\" checkout -q -b other");
        g.Flow("MoveToWorktree", "/write-tests", "Commit", "MergeToMain");

        var (code, stdout, stderr) = await g.Env.RunAsync();

        Assert.True(code == 1, stdout + stderr);
        var job = g.Env.Jobs()[3];
        Assert.Equal("fail", job["outcome"]);
        Assert.Contains("other", (string)job["summary"]);
        Assert.Contains("main", (string)job["summary"]);
        Assert.Equal(g.InitialHead, g.Head("main"));
        Assert.Equal(g.InitialHead, g.Head("other"));
        Assert.True(Directory.Exists(g.Worktree));
        Assert.True(g.BranchExists(g.RunId));
    }

    [Fact]
    public async Task MergeToMain_Conflict_AbortsAndLeavesEverythingInPlace()
    {
        using var g = new GitRunEnv();
        var mainHeadFile = Path.Combine(g.Env.Root, "main-head.txt");
        g.Harness($"""
            echo wt > a.txt
            echo main > "{g.Ws}/a.txt"
            git -C "{g.Ws}" commit -q -am main-change
            git -C "{g.Ws}" rev-parse HEAD > "{mainHeadFile}"
            """);
        g.Flow("MoveToWorktree", "/write-tests", "Commit", "MergeToMain");

        var (code, stdout, stderr) = await g.Env.RunAsync();

        Assert.True(code == 1, stdout + stderr);
        var job = g.Env.Jobs()[3];
        Assert.Equal("fail", job["outcome"]);
        Assert.Contains("conflict", (string)job["summary"]);
        Assert.Contains("git merge --abort", g.JobFile("4-mergetomain", "command-output.txt"));
        Assert.Equal(File.ReadAllText(mainHeadFile).Trim(), g.Head());
        Assert.Equal("", GitEnv.Git(g.Ws, "status", "--porcelain").Trim());
        Assert.False(File.Exists(Path.Combine(g.Ws, ".git", "MERGE_HEAD")));
        Assert.Equal("main\n", File.ReadAllText(Path.Combine(g.Ws, "a.txt")));
        Assert.True(Directory.Exists(g.Worktree));
        Assert.True(g.BranchExists(g.RunId));
        Assert.Equal(g.Worktree, g.Env.RunYaml()["worktree"]);
    }

    [Fact]
    public async Task CleanUpWorktree_UncommittedChangesInWorktree_FailsAndKeepsThem()
    {
        using var g = new GitRunEnv();
        g.Harness($"for d in {g.WorktreesGlob}; do echo dirty > \"$d/dirty.txt\"; done");
        g.Flow("MoveToWorktree", "MergeToMain", "/verify", "CleanUpWorktree");

        var (code, stdout, stderr) = await g.Env.RunAsync();

        Assert.True(code == 1, stdout + stderr);
        Assert.Equal("fail", g.Env.Jobs()[3]["outcome"]);
        Assert.Equal("dirty\n", File.ReadAllText(Path.Combine(g.Worktree, "dirty.txt")));
        Assert.True(g.BranchExists(g.RunId));
        var output = g.JobFile("4-cleanupworktree", "command-output.txt");
        Assert.Contains("git worktree remove", output);
        Assert.DoesNotContain(CommandLines(output), l => l.Contains("--force"));
    }

    [Fact]
    public async Task CleanUpWorktree_BranchNotMerged_FailsAndKeepsBranch()
    {
        using var g = new GitRunEnv();
        g.Harness($"for d in {g.WorktreesGlob}; do git -C \"$d\" commit -q --allow-empty -m extra; done");
        g.Flow("MoveToWorktree", "MergeToMain", "/verify", "CleanUpWorktree");

        var (code, stdout, stderr) = await g.Env.RunAsync();

        Assert.True(code == 1, stdout + stderr);
        Assert.Equal("fail", g.Env.Jobs()[3]["outcome"]);
        Assert.True(g.BranchExists(g.RunId));
        var output = g.JobFile("4-cleanupworktree", "command-output.txt");
        Assert.Contains($"git branch -d {g.RunId}", output);
        Assert.DoesNotContain(CommandLines(output), l => l.Contains(" -D"));
    }
}

public class WorktreeFlowsTests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "flows", "code-change-v1.yaml"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static Flow Shipped(string name) => FlowLoader.Load(Path.Combine(CodeChangeV4Tests.Legacy, name));

    [Fact]
    public void CodeChangeV2_EndsWithCommitThenPush() =>
        Assert.Equal(["/write-tests", "/pass-tests", "CheckTests", "/verify", "Commit", "Push"], Shipped("code-change-v2.yaml").Steps.Select(s => s.Action));

    [Fact]
    public void CodeChangeV3_WorksInAWorktree()
    {
        var v3 = Shipped("code-change-v3.yaml");
        Assert.Equal("code-change-v3", v3.Name);
        Assert.Equal(["MoveToWorktree", "/write-tests", "/pass-tests", "CheckTests", "/verify", "Commit", "MergeToMain", "Push", "CleanUpWorktree"],
            v3.Steps.Select(s => s.Action));
        var check2 = Shipped("code-change-v2.yaml").Steps.Single(s => s.Action == "CheckTests");
        var check3 = v3.Steps.Single(s => s.Action == "CheckTests");
        Assert.Equal((check2.Command, check2.CoverageDir, check2.MinLineRate, check2.Timeout), (check3.Command, check3.CoverageDir, check3.MinLineRate, check3.Timeout));
    }

    [Fact]
    public async Task CodeChangeV3_RunsEndToEnd_MergesPushesAndCleansUp()
    {
        using var g = new GitRunEnv();
        var env = g.Env;
        var shipped = Path.Combine(RepoRoot(), "flows");
        foreach (var f in Directory.GetFiles(Path.Combine(shipped, "actions")))
            File.Copy(f, Path.Combine(env.FlowDir, "actions", Path.GetFileName(f)), overwrite: true);
        var yaml = File.ReadAllText(Path.Combine(CodeChangeV4Tests.Legacy, "code-change-v3.yaml"));
        env.CheckScript(0.95);
        var swapped = Regex.Replace(yaml, @"^(\s*)command:.*$", $"$1command: sh {Path.Combine(env.Root, "check.sh")}", RegexOptions.Multiline);
        swapped = Regex.Replace(swapped, @"^(\s*)coverage_dir:.*$", "$1coverage_dir: cov", RegexOptions.Multiline);
        Assert.NotEqual(yaml, swapped);
        env.WriteFlow(swapped);

        var (code, stdout, stderr) = await env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("pass", env.RunYaml()["outcome"]);
        var id = g.RunId;
        // the agent's change lands in a merge commit on main
        Assert.Equal("main", GitEnv.Git(g.Ws, "rev-parse", "--abbrev-ref", "HEAD").Trim());
        Assert.Equal(3, GitEnv.Git(g.Ws, "rev-list", "--parents", "-n", "1", "HEAD").Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("prompt-", GitEnv.Git(g.Ws, "ls-tree", "--name-only", "HEAD^2"));
        Assert.Contains("prompt-", GitEnv.Git(g.Ws, "ls-tree", "--name-only", "HEAD"));
        // pushed
        Assert.Equal(g.Head(), GitEnv.Git(g.Remote, "rev-parse", "main").Trim());
        // cleaned up
        Assert.False(Directory.Exists(g.Worktree));
        Assert.False(g.BranchExists(id));
        Assert.Equal(g.Worktree, env.RunYaml()["worktree"]);
        var cleanup = g.JobFile("9-cleanupworktree", "command-output.txt");
        Assert.Contains("git worktree remove", cleanup);
        Assert.Contains($"git branch -d {id}", cleanup);
        Assert.DoesNotContain(WorktreeRunTests.CommandLines(cleanup), l => l.Contains("--force") || l.Contains(" -D"));
        Assert.StartsWith("# CleanUpWorktree\n", g.JobFile("9-cleanupworktree", "result.md"));
        Assert.StartsWith("# Push\n", g.JobFile("8-push", "result.md"));
        Assert.StartsWith("# Commit\n", g.JobFile("6-commit", "result.md"));
    }
}
