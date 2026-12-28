namespace SmallGraph.Providers.Git.Tests;

/// <summary>Problems that are not a finished Action: no report, a message on stderr, exit 2.</summary>
public class UsageTests
{
    private static void AssertRefused(Ran r)
    {
        Assert.Equal(2, r.Code);
        Assert.Null(r.Report);
        Assert.False(string.IsNullOrWhiteSpace(r.Error));
    }

    [Theory]
    [InlineData("frobnicate")]
    [InlineData("Commit")]
    [InlineData]
    public async Task UnknownSubcommand(params string[] args)
    {
        using var g = new GitEnv(repo: false);
        var git = new ScriptedGit();
        AssertRefused(await g.RunArgsAsync(args, git));
        Assert.Empty(git.Calls);
    }

    [Theory]
    [InlineData("commit", "SMALL_GRAPH_REPORT")]
    [InlineData("push", "SMALL_GRAPH_REPORT")]
    [InlineData("commit", "SMALL_GRAPH_INTENT")]
    [InlineData("commit", "SMALL_GRAPH_RUN_ID")]
    [InlineData("move-to-worktree", "SMALL_GRAPH_RUN_ID")]
    [InlineData("merge-to-main", "SMALL_GRAPH_START_FOLDER")]
    [InlineData("merge-to-main", "SMALL_GRAPH_RUN_ID")]
    [InlineData("clean-up-worktree", "SMALL_GRAPH_START_FOLDER")]
    [InlineData("clean-up-worktree", "SMALL_GRAPH_RUN_ID")]
    public async Task MissingInput_IsNamed(string command, string variable)
    {
        using var g = new GitEnv(repo: false);
        g.Vars.Remove(variable);
        var r = await g.RunAsync(command, new ScriptedGit());
        AssertRefused(r);
        Assert.Contains(variable, r.Error);
    }

    private sealed class NoGit : IGit
    {
        public Task<GitResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken ct) =>
            throw new GitNotStartedException("no git here");
    }

    [Theory]
    [MemberData(nameof(GitPortTests.Actions), MemberType = typeof(GitPortTests))]
    public async Task GitThatCannotStart(string command, string outcome)
    {
        _ = outcome;
        using var g = new GitEnv(repo: false);
        var r = await g.RunAsync(command, new NoGit());
        AssertRefused(r);
        Assert.Contains("no git here", r.Error);
    }

    [Fact]
    public async Task GitCli_RunsGit_SeparatingStdoutFromAllOutput()
    {
        using var g = new GitEnv(repo: false);
        var ok = await new GitCli().RunAsync(g.Ws, ["--version"], CancellationToken.None);
        Assert.Equal(0, ok.ExitCode);
        Assert.StartsWith("git version", ok.Stdout);

        var bad = await new GitCli().RunAsync(g.Ws, ["no-such-command"], CancellationToken.None);
        Assert.NotEqual(0, bad.ExitCode);
        Assert.Equal("", bad.Stdout);
        Assert.Contains("no-such-command", bad.Output);
    }

    [Fact]
    public async Task GitCli_ThrowsWhenGitCannotStart()
    {
        using var g = new GitEnv(repo: false);
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", g.Root);
            await Assert.ThrowsAsync<GitNotStartedException>(() => new GitCli().RunAsync(g.Ws, ["status"], CancellationToken.None));
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }
    }
}
