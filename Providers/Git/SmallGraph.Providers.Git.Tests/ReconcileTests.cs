namespace SmallGraph.Providers.Git.Tests;

/// <summary>Retrying an Action whose git effect was already applied, wholly or in part, before the report.</summary>
public class ReconcileTests
{
    [Theory]
    [InlineData("")]
    [InlineData("red-tests")]
    public async Task Commit_AlreadyMade_IsCommittedWithoutADuplicate(string label)
    {
        using var g = new GitEnv();
        g.Vars["SMALL_GRAPH_WITH_LABEL"] = label;
        g.Write("new.txt", "n\n");
        (await g.RunAsync("commit")).Is("committed", 0);
        var (head, commits) = (g.Head(), g.Commits());

        var r = await g.RunAsync("commit");

        r.Is("committed", 0);
        Assert.Contains(GitEnv.Git(g.Ws, "rev-parse", "--short", "HEAD").Trim(), r.Summary);
        Assert.Equal(head, g.Head());
        Assert.Equal(commits, g.Commits());
    }

    [Theory]
    [InlineData("`Slug.From`\n\nRun: 20260101T000000Z-0000")]                 // another Run
    [InlineData("`Slug.From` (red-tests)\n\nRun: " + GitEnv.RunId)]           // another label
    [InlineData("Something else\n\nRun: " + GitEnv.RunId)]                    // another title
    [InlineData("`Slug.From`")]                                               // no Run line
    public async Task Commit_HeadDoesNotMatch_IsNothingToCommit(string message)
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        g.CommitAll(message);
        var head = g.Head();

        (await g.RunAsync("commit")).Is("nothing-to-commit", 0);

        Assert.Equal(head, g.Head());
    }

    private static async Task<GitEnv> Moved()
    {
        var g = new GitEnv();
        g.Write(".gitignore", ".small-graph/\n");
        g.CommitAll("ignore");
        (await g.RunAsync("move-to-worktree")).Is("moved", 0);
        File.WriteAllText(Path.Combine(g.WorktreePath, "w.txt"), "w\n");
        g.CommitAll("wt", g.WorktreePath);
        return g;
    }

    private static void Merge(GitEnv g) => GitEnv.Git(g.Ws, "merge", "-q", "--no-ff", "--no-edit", GitEnv.RunId);

    private static string[] Commands(Ran r) => r.Output.Split('\n').Where(l => l.StartsWith("$ git ")).ToArray();

    [Fact]
    public async Task Merge_AlreadyApplied_IsMergedWithoutMergingAgain()
    {
        using var g = await Moved();
        Merge(g);
        var head = g.Head();

        var r = await g.RunAsync("merge-to-main");

        r.Is("merged", 0);
        Assert.Equal(g.Ws, r.Folder);
        Assert.Contains($"$ git merge-base --is-ancestor {GitEnv.RunId} main", Commands(r));
        Assert.DoesNotContain(Commands(r), l => l.StartsWith("$ git merge "));
        Assert.Equal(head, g.Head());
    }

    [Fact]
    public async Task Merge_InProgress_IsAbortedAndRetried()
    {
        using var g = await Moved();
        GitEnv.Git(g.Ws, "merge", "-q", "--no-ff", "--no-commit", GitEnv.RunId);
        Assert.True(File.Exists(Path.Combine(g.Ws, ".git", "MERGE_HEAD")));

        var r = await g.RunAsync("merge-to-main");

        r.Is("merged", 0);
        var commands = Commands(r).ToList();
        var abort = commands.IndexOf("$ git merge --abort");
        Assert.True(abort >= 0 && abort < commands.IndexOf($"$ git merge --no-ff --no-edit {GitEnv.RunId}"), r.Output);
        Assert.Equal(g.Head(GitEnv.RunId), g.Head("HEAD^2"));
    }

    [Fact]
    public async Task Merge_InProgressAndAbortFails_IsGitFailedWithoutMerging()
    {
        using var g = await Moved();
        GitEnv.Git(g.Ws, "merge", "-q", "--no-ff", "--no-commit", GitEnv.RunId);
        var head = g.Head();

        var r = await g.RunAsync("merge-to-main", new AbortFails());

        r.Is("git-failed", 1);
        Assert.Contains("cannot abort", r.Summary);
        Assert.DoesNotContain(Commands(r), l => l.StartsWith("$ git merge --no-ff"));
        Assert.Equal(head, g.Head());
    }

    /// <summary>Real git, except that a merge cannot be aborted.</summary>
    private sealed class AbortFails : IGit
    {
        public Task<GitResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken ct) =>
            args is ["merge", "--abort"]
                ? Task.FromResult(new GitResult(128, "", "fatal: cannot abort\n"))
                : new GitCli().RunAsync(dir, args, ct);
    }

    private static void AssertCleanedUp(GitEnv g, Ran r)
    {
        r.Is("cleaned-up", 0);
        Assert.False(Directory.Exists(g.WorktreePath));
        Assert.False(g.BranchExists(GitEnv.RunId));
        Assert.Equal(1, g.Worktrees());
    }

    [Fact]
    public async Task CleanUp_WorktreeAlreadyRemoved_DeletesTheBranch()
    {
        using var g = await Moved();
        Merge(g);
        GitEnv.Git(g.Ws, "worktree", "remove", g.WorktreePath);

        var r = await g.RunAsync("clean-up-worktree");

        AssertCleanedUp(g, r);
        Assert.DoesNotContain(Commands(r), l => l.StartsWith("$ git worktree remove"));
    }

    [Fact]
    public async Task CleanUp_AlreadyDone_IsCleanedUp()
    {
        using var g = await Moved();
        Merge(g);
        (await g.RunAsync("clean-up-worktree")).Is("cleaned-up", 0);

        var r = await g.RunAsync("clean-up-worktree");

        AssertCleanedUp(g, r);
        Assert.DoesNotContain(Commands(r), l => l.StartsWith("$ git worktree remove") || l.StartsWith("$ git branch -d"));
    }

    [Fact]
    public async Task CleanUp_DirectoryGoneButStillRegistered_RemovesTheRegistration()
    {
        using var g = await Moved();
        Merge(g);
        Directory.Delete(g.WorktreePath, true);

        AssertCleanedUp(g, await g.RunAsync("clean-up-worktree"));
    }
}
