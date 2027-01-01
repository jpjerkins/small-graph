namespace SmallFactory.Tests;

public class EndToEndTests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "flows", "code-change-v1.yaml"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public void ShippedPrompts_AreNonTrivial()
    {
        foreach (var a in new[] { "write-tests", "pass-tests", "verify" })
            Assert.True(File.ReadAllText(Path.Combine(RepoRoot(), "flows", "actions", a + ".md")).Length > 400, a);
    }
}
