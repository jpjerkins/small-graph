namespace SmallFactory.Tests;

/// <summary>Steps run through the built `small-graph-git`.</summary>
public class GitProviderRunnerTests
{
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
