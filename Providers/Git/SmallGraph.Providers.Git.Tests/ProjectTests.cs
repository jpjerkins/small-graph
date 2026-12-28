namespace SmallGraph.Providers.Git.Tests;

public class ProjectTests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "SmallFactory.slnx"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public void AssemblyIsNamedSmallGraphGit() => Assert.Equal("small-graph-git", typeof(GitProvider).Assembly.GetName().Name);

    [Theory]
    [InlineData("Providers/Git/SmallGraph.Providers.Git/SmallGraph.Providers.Git.csproj")]
    [InlineData("Providers/Git/SmallGraph.Providers.Git.Tests/SmallGraph.Providers.Git.Tests.csproj")]
    public void IsInTheSolutionAndReferencesNoSmallFactoryProject(string project)
    {
        Assert.Contains(project, File.ReadAllText(Path.Combine(RepoRoot(), "SmallFactory.slnx")));
        var xml = System.Xml.Linq.XDocument.Load(Path.Combine(RepoRoot(), project));
        Assert.DoesNotContain(xml.Descendants("ProjectReference"), r => ((string?)r.Attribute("Include"))!.Contains("SmallFactory."));
    }
}
