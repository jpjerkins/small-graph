namespace SmallGraph.Providers.Git.Tests;

/// <summary>merge-to-main and clean-up-worktree act on the start folder, wherever they are launched.</summary>
public class MergeAndCleanUpTests
{
    /// <summary>A repository with the Run's worktree already made.</summary>
    private static async Task<(GitEnv G, string Elsewhere)> Moved()
    {
        var g = new GitEnv();
        g.Write(".gitignore", ".small-graph/\n");
        g.CommitAll("ignore");
        (await g.RunAsync("move-to-worktree")).Is("moved", 0);
        return (g, Directory.CreateDirectory(Path.Combine(g.Root, "elsewhere")).FullName);
    }

    private static void CommitInWorktree(GitEnv g, string file, string text)
    {
        File.WriteAllText(Path.Combine(g.WorktreePath, file), text);
        g.CommitAll("wt", g.WorktreePath);
    }

    [Fact]
    public async Task MergeToMain_MakesAMergeCommitInTheStartFolder()
    {
        var (g, elsewhere) = await Moved();
        using var _ = g;
        CommitInWorktree(g, "w.txt", "w\n");

        var r = await g.RunAsync("merge-to-main", folder: elsewhere);

        r.Is("merged", 0);
        Assert.Equal($"merged {GitEnv.RunId} into main", r.Summary);
        Assert.Equal(g.Ws, r.Folder);
        Assert.Equal(g.Head(GitEnv.RunId), g.Head("HEAD^2"));
        Assert.Contains($"$ git merge --no-ff --no-edit {GitEnv.RunId}", r.Output);
    }

    [Fact]
    public async Task MergeToMain_AlreadyUpToDate_IsMerged()
    {
        var (g, _) = await Moved();
        using var __ = g;
        (await g.RunAsync("merge-to-main")).Is("merged", 0);
    }

    [Fact]
    public async Task MergeToMain_StartFolderNotOnDefaultBranch_FailsWithoutMerging()
    {
        var (g, elsewhere) = await Moved();
        using var _ = g;
        CommitInWorktree(g, "w.txt", "w\n");
        GitEnv.Git(g.Ws, "checkout", "-q", "-b", "other");
        var head = g.Head();

        var r = await g.RunAsync("merge-to-main", folder: elsewhere);

        r.Is("git-failed", 1);
        Assert.Equal("workspace is on 'other', not the default branch 'main'; nothing merged", r.Summary);
        Assert.Equal(head, g.Head());
        Assert.Equal(head, g.Head("main"));
    }

    [Fact]
    public async Task MergeToMain_Conflict_AbortsAndReportsMergeConflict()
    {
        var (g, _) = await Moved();
        using var __ = g;
        CommitInWorktree(g, "a.txt", "wt\n");
        g.Write("a.txt", "main\n");
        g.CommitAll("main change");
        var head = g.Head();

        var r = await g.RunAsync("merge-to-main");

        r.Is("merge-conflict", 1);
        Assert.StartsWith("merge conflict (exit 1); merge aborted: ", r.Summary);
        Assert.Contains("$ git merge --abort", r.Output);
        Assert.Equal(head, g.Head());
        Assert.Equal("", GitEnv.Git(g.Ws, "status", "--porcelain").Trim());
        Assert.True(Directory.Exists(g.WorktreePath));
        Assert.True(g.BranchExists(GitEnv.RunId));
    }

    [Fact]
    public async Task CleanUpWorktree_RemovesTheWorktreeAndMergedBranch()
    {
        var (g, elsewhere) = await Moved();
        using var _ = g;

        var r = await g.RunAsync("clean-up-worktree", folder: elsewhere);

        r.Is("cleaned-up", 0);
        Assert.Equal($"removed worktree {g.WorktreePath} and branch {GitEnv.RunId}", r.Summary);
        Assert.False(Directory.Exists(g.WorktreePath));
        Assert.False(g.BranchExists(GitEnv.RunId));
    }

    [Fact]
    public async Task CleanUpWorktree_UncommittedChanges_FailsAndKeepsThem()
    {
        var (g, _) = await Moved();
        using var __ = g;
        var dirty = Path.Combine(g.WorktreePath, "dirty.txt");
        File.WriteAllText(dirty, "dirty\n");

        var r = await g.RunAsync("clean-up-worktree");

        r.Is("git-failed", 1);
        Assert.Contains("git worktree failed", r.Summary);
        Assert.True(File.Exists(dirty));
        Assert.True(g.BranchExists(GitEnv.RunId));
        Assert.DoesNotContain("--force", CommandLines(r.Output));
    }

    [Fact]
    public async Task CleanUpWorktree_UnmergedBranch_FailsAndKeepsIt()
    {
        var (g, _) = await Moved();
        using var __ = g;
        CommitInWorktree(g, "w.txt", "w\n");

        var r = await g.RunAsync("clean-up-worktree");

        r.Is("git-failed", 1);
        Assert.Contains("git branch failed", r.Summary);
        Assert.True(g.BranchExists(GitEnv.RunId));
        Assert.DoesNotContain(" -D", CommandLines(r.Output));
    }

    // git's own hints mention --force and -D
    private static string CommandLines(string output) => string.Join('\n', output.Split('\n').Where(l => l.StartsWith("$ git")));
}
