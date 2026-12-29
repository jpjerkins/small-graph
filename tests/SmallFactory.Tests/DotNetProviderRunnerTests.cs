namespace SmallFactory.Tests;

/// <summary>Steps run through the built `small-graph-dotnet`.</summary>
public class DotNetProviderRunnerTests
{
    [Fact]
    public async Task TimeoutOfTheBuiltProvider_LeavesNoTemporaryWorktree()
    {
        using var g = new GitEnv();
        var where = Path.Combine(g.Root, "where");
        // hangs in the base worktree
        var command = $"if [ \"$(pwd -P)\" != \"$(cd '{g.Ws}' && pwd -P)\" ]; then pwd -P > '{where}'; sleep 30; fi";
        var step = DirectStep.Command("CheckTestInventory", command, TimeSpan.FromSeconds(5));

        var r = await DirectStep.RunAsync(g, step);

        Assert.True(r.IsT1, r.ToString());
        Assert.StartsWith("timed out after ", r.AsT1.Reason);
        Assert.False(Directory.Exists(File.ReadAllText(where).Trim()));
        Assert.Single(GitEnv.Git(g.Ws, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("$ git worktree add", File.ReadAllText(Path.Combine(g.JobDir, "command-output.txt"))); // the provider's log
    }

    [Theory]
    [InlineData("RedCheck")]
    [InlineData("TestInventory")]
    [InlineData("GitSession")]
    public void BuiltInVersionsAreDeleted(string type) => Assert.Null(typeof(Cli).Assembly.GetType("SmallFactory." + type));
}
