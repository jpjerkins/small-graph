namespace SmallFactory.Tests.Capacity;

public class CapacityDocsTests
{
    private static string Read(string rel)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d.FullName, "SmallFactory.slnx"))) d = d.Parent!;
        return File.ReadAllText(Path.Combine(d.FullName, rel));
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/cli.md")]
    public void DocsNoLongerMentionClaudeJson(string file) => Assert.DoesNotContain("claude.json", Read(file));

    [Theory]
    [InlineData("README.md")]
    [InlineData("docs/cli.md")]
    public void DocsDescribeTheClaudeProbe(string file)
    {
        var t = Read(file);
        Assert.Contains("claude -p", t);
        Assert.Contains("Haiku", t);
        Assert.Contains("$0.01", t);
        Assert.Contains("PATH", t);
        Assert.Contains("Pro/Max", t);
        Assert.Contains("policy.md", t);
    }
}
