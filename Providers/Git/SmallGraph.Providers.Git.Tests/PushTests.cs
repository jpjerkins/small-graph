namespace SmallGraph.Providers.Git.Tests;

public class PushTests
{
    private static Task<Ran> Push(GitEnv g) => g.RunAsync("push");

    [Fact]
    public async Task PushesUnpushedCommits()
    {
        using var g = new GitEnv();
        g.Write("b.txt", "b\n");
        g.CommitAll("local");
        var r = await Push(g);
        r.Is("pushed", 0);
        Assert.Equal("pushed", r.Summary);
        Assert.Equal(g.Head(), g.RemoteHead());
    }

    [Fact]
    public async Task IsPlainGitPush_AndDoesNotStageOrCommit()
    {
        using var g = new GitEnv();
        g.Write("b.txt", "b\n");
        g.CommitAll("local");
        g.Write("uncommitted.txt", "u\n");
        var before = g.Head();
        var r = await Push(g);
        Assert.Contains("$ git push", r.Output);
        foreach (var bad in new[] { "--force", "--set-upstream", "-u ", "origin main", "git add", "git commit" })
            Assert.DoesNotContain(bad, r.Output);
        Assert.Equal(before, g.Head());
        Assert.Contains("uncommitted.txt", GitEnv.Git(g.Ws, "status", "--porcelain"));
    }

    [Theory]
    [InlineData(false)] // upstream equals HEAD
    [InlineData(true)]  // upstream contains HEAD
    public async Task UpstreamAlreadyHasHead_IsPushedWithoutPushing(bool upstreamAhead)
    {
        using var g = new GitEnv();
        if (upstreamAhead)
        {
            var other = Path.Combine(g.Root, "other");
            GitEnv.Git(g.Root, "clone", "-q", g.Remote, other);
            File.WriteAllText(Path.Combine(other, "o.txt"), "o\n");
            GitEnv.Git(other, "add", "-A");
            GitEnv.Git(other, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "o");
            GitEnv.Git(other, "push", "-q");
            GitEnv.Git(g.Ws, "fetch", "-q");
        }
        var remote = g.RemoteHead();

        var r = await Push(g);

        r.Is("pushed", 0);
        Assert.DoesNotContain("$ git push", r.Output);
        Assert.Equal(remote, g.RemoteHead());
    }

    [Fact]
    public async Task NoUpstream_FailsWithPushFailedAndGitOutputTail()
    {
        using var g = new GitEnv(upstream: false);
        var r = await Push(g);
        r.Is("git-failed", 1);
        Assert.StartsWith("git push failed (exit 128): fatal: ", r.Summary);
        Assert.Contains("upstream", r.Summary);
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
        g.CommitAll("local");
        var r = await Push(g);
        r.Is("git-failed", 1);
        Assert.Contains("push failed", r.Summary);
        Assert.Contains("rejected", r.Summary);
    }

    [Fact]
    public async Task NotAGitRepository_FailsWithPushFailed()
    {
        using var g = new GitEnv(repo: false);
        var r = await Push(g);
        r.Is("git-failed", 1);
        Assert.Contains("push failed", r.Summary);
        Assert.Contains("not a git repository", r.Summary, StringComparison.OrdinalIgnoreCase);
    }
}
