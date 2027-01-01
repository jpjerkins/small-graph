using System.Text.RegularExpressions;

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
    public async Task ShippedInitialFlow_RunsEndToEndWithFakes()
    {
        using var env = new TestEnv();
        var shipped = Path.Combine(RepoRoot(), "flows");
        Directory.Delete(env.FlowDir, true);
        Directory.CreateDirectory(Path.Combine(env.FlowDir, "actions"));
        foreach (var f in Directory.GetFiles(Path.Combine(shipped, "actions")))
            File.Copy(f, Path.Combine(env.FlowDir, "actions", Path.GetFileName(f)));
        var yaml = File.ReadAllText(Path.Combine(CodeChangeV4Tests.Legacy, "code-change-v1.yaml"));
        env.CheckScript(0.95);
        var swapped = Regex.Replace(yaml, @"^(\s*)command:.*$", $"$1command: sh {Path.Combine(env.Root, "check.sh")}", RegexOptions.Multiline);
        swapped = Regex.Replace(swapped, @"^(\s*)coverage_dir:.*$", "$1coverage_dir: cov", RegexOptions.Multiline);
        Assert.NotEqual(yaml, swapped);
        env.WriteFlow(swapped);

        var (code, stdout, stderr) = await env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("pass", env.RunYaml()["outcome"]);
        Assert.Equal(["/write-tests", "/pass-tests", "CheckTests", "/verify"], env.Jobs().Select(j => (string)j["action"]));
        var prompt = File.ReadAllText(Path.Combine(env.RunDir, "jobs", "4-verify", "prompt.md"));
        Assert.Contains("independent", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("jobs", prompt);
    }

    [Fact]
    public void ShippedPrompts_AreNonTrivial()
    {
        foreach (var a in new[] { "write-tests", "pass-tests", "verify" })
            Assert.True(File.ReadAllText(Path.Combine(RepoRoot(), "flows", "actions", a + ".md")).Length > 400, a);
    }
}
