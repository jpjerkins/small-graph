namespace SmallFactory.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Cli_does_not_reference_tomlyn() =>
        Assert.DoesNotContain(typeof(Cli).Assembly.GetReferencedAssemblies(), a => a.Name == "Tomlyn");

    [Fact]
    public void Only_GitCli_starts_git()
    {
        var hits = Directory.EnumerateFiles(Path.Combine(TestEnv.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => Enumerable.Repeat(Path.GetFileName(f), File.ReadAllText(f).Split("ProcessStartInfo(\"git\")").Length - 1));
        Assert.Equal("GitCli.cs", Assert.Single(hits));
    }

    [Theory]
    [InlineData("run.yaml")]
    [InlineData("journal.jsonl")]
    [InlineData("intent.md")]
    public void Only_FileRunStore_names_the_run_files(string name)
    {
        var hits = Directory.EnumerateFiles(Path.Combine(TestEnv.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains($"\"{name}\"")).Select(f => Path.GetFileName(f));
        Assert.Equal("FileRunStore.cs", Assert.Single(hits));
    }
}
