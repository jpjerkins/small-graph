namespace SmallGraph.Providers.Git.Tests;

public class GitPortTests
{
    public static readonly TheoryData<string, string> Actions = new()
    {
        { "commit", "committed" }, { "push", "pushed" }, { "move-to-worktree", "moved" },
        { "merge-to-main", "merged" }, { "clean-up-worktree", "cleaned-up" },
    };

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task ReachesGitOnlyThroughThePort_AndLogsEachCommandBeforeItsOutput(string command, string outcome)
    {
        using var g = new GitEnv(repo: false);
        var bin = Directory.CreateDirectory(Path.Combine(g.Root, "bin")).FullName;
        var marker = Path.Combine(g.Root, "git-ran");
        var fake = Path.Combine(bin, "git");
        File.WriteAllText(fake, $"#!/bin/sh\ntouch '{marker}'\n");
        g.MakeExecutable(fake);
        var path = Environment.GetEnvironmentVariable("PATH");
        var git = new ScriptedGit();
        Ran r;
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + path);
            r = await g.RunAsync(command, git);
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }

        r.Is(outcome, 0);
        Assert.False(File.Exists(marker), "a real git process ran");
        Assert.NotEmpty(git.Calls);
        // An argument may span lines (a commit body): compare by first line.
        Assert.Equal(git.Calls.Select(c => $"$ git {c.Line.Split('\n')[0]}"), r.Output.Split('\n').Where(l => l.StartsWith("$ git ")));
    }

    [Fact]
    public async Task OutputOfACommandFollowsIt()
    {
        using var g = new GitEnv(repo: false);
        var r = await g.RunAsync("push", new ScriptedGit(l => l == "push" ? ScriptedGit.Exit(0, "", "To remote\n") : null));
        Assert.Contains("$ git push\nTo remote\n", r.Output.Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData("commit", "add ", "git add failed (exit 128): fatal: boom")]
    [InlineData("commit", "diff --cached", "git diff failed (exit 128): fatal: boom")]
    [InlineData("commit", "commit ", "git commit failed (exit 128): fatal: boom")]
    [InlineData("commit", "rev-parse --short", "git rev-parse failed (exit 128): fatal: boom")]
    [InlineData("push", "push", "git push failed (exit 128): fatal: boom")]
    [InlineData("move-to-worktree", "rev-parse --verify --quiet", "git rev-parse failed (exit 128): fatal: boom")]
    [InlineData("move-to-worktree", "worktree add ", "git worktree failed (exit 128): fatal: boom")]
    [InlineData("merge-to-main", "rev-parse --abbrev-ref HEAD", "git rev-parse failed (exit 128): fatal: boom")]
    [InlineData("clean-up-worktree", "worktree remove ", "git worktree failed (exit 128): fatal: boom")]
    [InlineData("clean-up-worktree", "branch -d", "git branch failed (exit 128): fatal: boom")]
    public async Task UnexpectedGitExit_IsGitFailed(string command, string failing, string summary)
    {
        using var g = new GitEnv(repo: false);
        // Clean-up only removes what exists, so its cases need the worktree and branch present.
        var cleaning = command == "clean-up-worktree";
        if (cleaning) Directory.CreateDirectory(g.WorktreePath);
        var git = new ScriptedGit(l => l.StartsWith(failing) ? ScriptedGit.Exit(128, "", "fatal: boom\n")
            : cleaning && l.StartsWith("worktree list") ? ScriptedGit.Exit(0, $"worktree {g.WorktreePath}\n")
            : cleaning && l.StartsWith("rev-parse --verify") ? ScriptedGit.Exit(0, "abc123\n")
            : null);

        var r = await g.RunAsync(command, git);

        r.Is("git-failed", 1);
        Assert.Equal(summary, r.Summary);
        Assert.Contains("fatal: boom", r.Output);
    }

    [Fact]
    public async Task LongGitOutput_IsCutToItsTailInTheSummary()
    {
        using var g = new GitEnv(repo: false);
        var text = new string('x', 600) + "END";
        var r = await g.RunAsync("push", new ScriptedGit(_ => ScriptedGit.Exit(1, "", text)));
        Assert.Equal($"git push failed (exit 1): …{text[^500..]}", r.Summary);
    }

    [Fact]
    public async Task MergeConflict_AbortsAndKeepsItsMessage()
    {
        using var g = new GitEnv(repo: false);
        var git = new ScriptedGit(l => l.StartsWith("merge --no-ff") ? ScriptedGit.Exit(1, "", "CONFLICT in a.txt\n") : null);

        var r = await g.RunAsync("merge-to-main", git);

        r.Is("merge-conflict", 1);
        Assert.Equal("merge conflict (exit 1); merge aborted: CONFLICT in a.txt", r.Summary);
        Assert.Equal("merge --abort", git.Calls[^1].Line);
    }

    [Fact]
    public async Task FailedMergeAbort_IsReportedAsAGitFailure()
    {
        using var g = new GitEnv(repo: false);
        var git = new ScriptedGit(l => l == "merge --abort" ? ScriptedGit.Exit(128, "", "fatal: cannot abort\n")
            : l.StartsWith("merge ") ? ScriptedGit.Exit(1, "", "CONFLICT\n") : null);

        var r = await g.RunAsync("merge-to-main", git);

        r.Is("git-failed", 1);
        Assert.Equal("git merge failed (exit 128): fatal: cannot abort", r.Summary);
    }

    [Theory]
    [InlineData("commit", false)]
    [InlineData("push", false)]
    [InlineData("move-to-worktree", false)]
    [InlineData("merge-to-main", true)]
    [InlineData("clean-up-worktree", true)]
    public async Task WorksInTheStartFolderOrTheCurrentFolder(string command, bool inStartFolder)
    {
        using var g = new GitEnv(repo: false);
        var current = Directory.CreateDirectory(Path.Combine(g.Root, "current")).FullName;
        var git = new ScriptedGit();

        await g.RunAsync(command, git, current);

        Assert.All(git.Calls, c => Assert.Equal(inStartFolder ? g.Ws : current, c.Dir));
    }
}
