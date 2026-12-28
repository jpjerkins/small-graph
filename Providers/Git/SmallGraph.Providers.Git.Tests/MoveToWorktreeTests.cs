namespace SmallGraph.Providers.Git.Tests;

public class MoveToWorktreeTests
{
    private static Task<Ran> Move(GitEnv g) => g.RunAsync("move-to-worktree");

    [Fact]
    public async Task CreatesRunIdBranchInWorktreeUnderSmallGraph_AndReportsItsFolder()
    {
        using var g = new GitEnv();
        var r = await Move(g);
        r.Is("moved", 0);
        Assert.Equal($"created branch {GitEnv.RunId} in worktree {g.WorktreePath}", r.Summary);
        Assert.Equal(g.WorktreePath, r.Folder);
        Assert.True(g.BranchExists(GitEnv.RunId));
        Assert.Equal(GitEnv.RunId, GitEnv.Git(g.WorktreePath, "rev-parse", "--abbrev-ref", "HEAD").Trim());
        Assert.Equal(g.Head("main"), g.Head(GitEnv.RunId));
        Assert.True(File.Exists(Path.Combine(g.WorktreePath, "a.txt")));
        Assert.Contains("$ git worktree add", r.Output);
    }

    [Fact]
    public async Task BranchesOffLocalDefaultBranchNamedByOriginHead()
    {
        using var g = new GitEnv(branch: "trunk");
        Assert.Equal("refs/remotes/origin/trunk", GitEnv.Git(g.Ws, "symbolic-ref", "refs/remotes/origin/HEAD").Trim());
        g.Write("local.txt", "l\n");
        g.CommitAll("local trunk commit");
        var trunk = g.Head("trunk");
        GitEnv.Git(g.Ws, "checkout", "-q", "-b", "feature");
        g.Write("f.txt", "f\n");
        g.CommitAll("feature commit");

        (await Move(g)).Is("moved", 0);
        Assert.Equal(trunk, g.Head(GitEnv.RunId));
    }

    [Fact]
    public async Task WithoutOriginHead_BranchesOffMain()
    {
        using var g = new GitEnv(upstream: false);
        var main = g.Head("main");
        GitEnv.Git(g.Ws, "checkout", "-q", "-b", "other");
        g.Write("o.txt", "o\n");
        g.CommitAll("other commit");

        (await Move(g)).Is("moved", 0);
        Assert.Equal(main, g.Head(GitEnv.RunId));
    }

    [Fact]
    public async Task NotAGitRepository_FailsAndCreatesNoWorktree()
    {
        using var g = new GitEnv(repo: false);
        (await Move(g)).Is("git-failed", 1);
        Assert.False(Directory.Exists(g.WorktreePath));
    }

    [Fact]
    public async Task BranchAlreadyExists_FailsAndCreatesNoWorktree()
    {
        using var g = new GitEnv();
        g.Write("x.txt", "x\n");
        g.CommitAll("x");
        GitEnv.Git(g.Ws, "branch", GitEnv.RunId, "HEAD~1");
        var branchBefore = g.Head(GitEnv.RunId);
        (await Move(g)).Is("git-failed", 1);
        Assert.False(Directory.Exists(g.WorktreePath));
        Assert.Equal(branchBefore, g.Head(GitEnv.RunId));
        Assert.Equal(1, g.Worktrees());
    }

    [Fact]
    public async Task WorktreePathAlreadyExists_FailsAndCreatesNoBranch()
    {
        using var g = new GitEnv();
        Directory.CreateDirectory(g.WorktreePath);
        (await Move(g)).Is("git-failed", 1);
        Assert.False(g.BranchExists(GitEnv.RunId));
        Assert.Equal(1, g.Worktrees());
        Assert.Empty(Directory.EnumerateFileSystemEntries(g.WorktreePath));
    }
}
