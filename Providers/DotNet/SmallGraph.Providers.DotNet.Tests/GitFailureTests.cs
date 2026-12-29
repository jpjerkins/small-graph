namespace SmallGraph.Providers.DotNet.Tests;

/// <summary>One rule for every git command: an unexpected exit is `git-failed`, a git that cannot start is refused.</summary>
public class GitFailureTests
{
    private static DotNetEnv Env()
    {
        var g = new DotNetEnv(repo: false);
        g.Vars["SMALL_GRAPH_WITH_TEST_NAME"] = "A.B";
        g.Vars["SMALL_GRAPH_WITH_EXPECTED_FAILURE"] = "boom";
        return g;
    }

    private static bool Cleanup(string line) => line.StartsWith("worktree remove --force") || line == "worktree prune";

    [Theory]
    [InlineData("check-red", "rev-parse --verify", 128)]
    [InlineData("check-red", "diff ", 128)]
    [InlineData("check-red", "ls-files", 128)]
    [InlineData("check-red", "worktree add ", 128)]
    [InlineData("check-test-inventory", "rev-parse --verify", 128)]
    [InlineData("check-test-inventory", "rev-parse --show-prefix", 129)]
    [InlineData("check-test-inventory", "worktree add ", 128)]
    public async Task UnexpectedExit_IsGitFailedWithTheGitMessage_AndEveryCommandIsLogged(string action, string command, int exit)
    {
        using var g = Env();
        var git = new ScriptedGit(l => l.StartsWith(command) ? ScriptedGit.Exit(exit, "", "fatal: boom\n") : null);

        var r = await g.RunAsync(action, git);

        r.Is("git-failed", 1);
        Assert.Equal($"git {command.Split(' ')[0]} failed (exit {exit}): fatal: boom", r.Summary);
        Assert.Contains("fatal: boom", r.Output);
        var lines = git.Calls.Select(c => c.Line).Where(l => !Cleanup(l)).ToList();
        Assert.Equal(lines.Select(l => $"$ git {l}"),
            r.Output.Split('\n').Where(l => l.StartsWith("$ git ") && !Cleanup(l["$ git ".Length..])));
    }

    private sealed class NoGit : IGit
    {
        public Task<GitResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken ct) =>
            throw new GitNotStartedException("no git here");
    }

    [Theory]
    [InlineData("check-red")]
    [InlineData("check-test-inventory")]
    public async Task GitThatCannotStart_IsRefused(string action)
    {
        using var g = Env();
        var r = await g.RunAsync(action, new NoGit());
        r.Refused();
        Assert.Contains("no git here", r.Error);
    }

    [Fact]
    public async Task GitCli_RunsGit_SeparatingStdoutFromAllOutput()
    {
        using var g = new DotNetEnv(repo: false);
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
        using var g = new DotNetEnv(repo: false);
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", g.Root);
            await Assert.ThrowsAsync<GitNotStartedException>(() => new GitCli().RunAsync(g.Ws, ["status"], CancellationToken.None));
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }
    }
}
