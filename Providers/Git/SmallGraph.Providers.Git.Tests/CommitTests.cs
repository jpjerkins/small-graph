namespace SmallGraph.Providers.Git.Tests;

public class CommitTests
{
    private static Task<Ran> Commit(GitEnv g) => g.RunAsync("commit");

    [Fact]
    public async Task CommitsAllChanges_WithShortHash_AndDoesNotPush()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        g.Write("a.txt", "changed\n");
        var before = g.Commits();
        var remoteBefore = g.RemoteHead();
        var r = await Commit(g);
        r.Is("committed", 0);
        Assert.Equal(before + 1, g.Commits());
        Assert.Equal($"committed {GitEnv.Git(g.Ws, "rev-parse", "--short", "HEAD").Trim()}", r.Summary);
        Assert.Contains(g.HeadFiles(), l => l.StartsWith("A") && l.EndsWith("new.txt"));
        Assert.Contains(g.HeadFiles(), l => l.StartsWith("M") && l.EndsWith("a.txt"));
        Assert.Equal(remoteBefore, g.RemoteHead());
        Assert.DoesNotContain("$ git push", r.Output);
        Assert.Contains("$ git add", r.Output);
        Assert.Contains("$ git commit", r.Output);
    }

    [Fact]
    public async Task StagesDeletions()
    {
        using var g = new GitEnv();
        File.Delete(Path.Combine(g.Ws, "a.txt"));
        (await Commit(g)).Is("committed", 0);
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
        (await Commit(g)).Is("committed", 0);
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
        (await Commit(g)).Is("committed", 0);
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
        (await Commit(g)).Is("committed", 0);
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
        var r = await Commit(g);
        r.Is("git-failed", 1);
        Assert.StartsWith("git add failed (exit 128): ", r.Summary);
        Assert.Contains("index.lock", r.Summary);
        Assert.DoesNotContain("$ git commit", r.Output);
        File.Delete(Path.Combine(g.Ws, ".git", "index.lock"));
        Assert.Equal(before, g.Commits());
    }

    [Fact]
    public async Task OnlySmallGraphChanges_MeansNothingToCommit()
    {
        using var g = new GitEnv();
        g.Write(".small-graph/extra/file.txt", "e\n");
        var before = g.Head();
        var r = await Commit(g);
        r.Is("nothing-to-commit", 0);
        Assert.Equal("nothing to commit", r.Summary);
        Assert.Equal(before, g.Head());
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
    public async Task LabelIsAddedToTheTitle()
    {
        using var g = new GitEnv();
        g.Vars["SMALL_GRAPH_WITH_LABEL"] = "red";
        g.Write("new.txt", "n\n");
        (await Commit(g)).Is("committed", 0);
        Assert.Equal("`Slug.From` (red)", GitEnv.Git(g.Ws, "log", "-1", "--format=%s").TrimEnd('\n'));
    }

    [Fact]
    public async Task IntentWithoutBody_CommitsTitleAndRunOnly()
    {
        using var g = new GitEnv();
        File.WriteAllText(g.Intent, "# Intent: T\r\n\r\n## Requirements\r\n");
        g.Write("new.txt", "n\n");
        (await Commit(g)).Is("committed", 0);
        Assert.Equal($"T\n\nRun: {GitEnv.RunId}", GitEnv.Git(g.Ws, "log", "-1", "--format=%B").TrimEnd('\n'));
    }

    [Fact]
    public async Task NoUpstream_StillCommits_BecauseCommitDoesNotPush()
    {
        using var g = new GitEnv(upstream: false);
        g.Write("new.txt", "n\n");
        var before = g.Commits();
        (await Commit(g)).Is("committed", 0);
        Assert.Equal(before + 1, g.Commits());
    }

    [Fact]
    public async Task NotAGitRepository_Fails()
    {
        using var g = new GitEnv(repo: false);
        var r = await Commit(g);
        r.Is("git-failed", 1);
        Assert.Contains("not a git repository", r.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Add a thing\n\n## Requirements\n")]
    [InlineData("")]
    public async Task IntentWithoutTitleLine_Fails(string text)
    {
        using var g = new GitEnv();
        File.WriteAllText(g.Intent, text);
        g.Write("new.txt", "n\n");
        var before = g.Commits();
        var r = await Commit(g);
        r.Is("git-failed", 1);
        Assert.Contains("# Intent", r.Summary);
        Assert.Equal(before, g.Commits());
    }

    [Fact]
    public async Task CommitFailure_Fails()
    {
        using var g = new GitEnv();
        g.Write("new.txt", "n\n");
        g.MakeExecutable(g.Write(".git/hooks/pre-commit", "#!/bin/sh\nexit 1\n"));
        var r = await Commit(g);
        r.Is("git-failed", 1);
        Assert.Contains("commit failed", r.Summary, StringComparison.OrdinalIgnoreCase);
    }
}
