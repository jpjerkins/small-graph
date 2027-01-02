using System.Diagnostics;

namespace SmallFactory.Tests;

public class GitProviderInstallTests
{
    private static (int Code, string Output) Sh(ProcessStartInfo psi)
    {
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output + error.Result);
    }

    [Fact]
    public void InstallScriptAlsoInstallsTheProvider()
    {
        using var env = new ScriptEnv();
        // a fake `dotnet publish <project> ... -o <dir>` that leaves an executable announcing which project it was
        var dotnet = env.Script("dotnet", """
            project=$2
            while [ $# -gt 0 ]; do [ "$1" = -o ] && out=$2; shift; done
            case $project in *Providers/Git/*) name=small-graph-git ;; *Providers/DotNet/*) name=small-graph-dotnet ;; *) name=small-graph ;; esac
            mkdir -p "$out"
            printf '#!/bin/sh\necho installed-%s\n' "$name" > "$out/$name"
            chmod +x "$out/$name"
            """);
        var bin = Path.Combine(env.Root, "bin");
        var install = new ProcessStartInfo("/bin/sh");
        install.ArgumentList.Add(Path.Combine(TestEnv.RepoRoot, "scripts", "install.sh"));
        install.Environment["PATH"] = Path.GetDirectoryName(dotnet) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        install.Environment["PREFIX"] = Path.Combine(env.Root, "prefix");
        install.Environment["BIN_DIR"] = bin;
        // install.sh links skills under HOME: keep the run away from the real one
        install.Environment["HOME"] = Path.Combine(env.Root, "home");
        install.Environment.Remove("SMALL_GRAPH_HOME");

        var (code, output) = Sh(install);

        Assert.True(code == 0, output);
        Assert.Equal("installed-small-graph-git\n", Sh(new ProcessStartInfo(Path.Combine(bin, "small-graph-git"))).Output);
        Assert.Equal("installed-small-graph\n", Sh(new ProcessStartInfo(Path.Combine(bin, "small-graph"))).Output);
        Assert.Equal("installed-small-graph-dotnet\n", Sh(new ProcessStartInfo(Path.Combine(bin, "small-graph-dotnet"))).Output);
    }

    [Theory]
    [InlineData("README.md", new[] { "small-graph-git", "SMALL_GRAPH_REPORT" })]
    [InlineData("docs/cli.md", new[]
    {
        "small-graph-git", "commit", "push", "move-to-worktree", "merge-to-main", "clean-up-worktree",
        "SMALL_GRAPH_REPORT", "SMALL_GRAPH_INTENT", "SMALL_GRAPH_START_FOLDER", "SMALL_GRAPH_RUN_ID", "SMALL_GRAPH_WITH_LABEL",
    })]
    [InlineData("README.md", new[] { "small-graph-dotnet", "check-tests", "check-red", "check-test-inventory", "details" })]
    [InlineData("docs/cli.md", new[]
    {
        "small-graph-dotnet", "check-tests", "check-red", "check-test-inventory", "details",
        "SMALL_GRAPH_WITH_COMMAND", "SMALL_GRAPH_WITH_COVERAGE_DIR", "SMALL_GRAPH_WITH_MIN_LINE_RATE", "SMALL_GRAPH_WITH_TEST_NAME",
        "SMALL_GRAPH_WITH_EXPECTED_FAILURE", "SMALL_GRAPH_WITH_BASE_COMMIT", "SMALL_GRAPH_WITH_FROZEN",
        "passed", "tests-failed", "coverage-low", "coverage-unknown", "red-confirmed", "red-not-confirmed",
        "inventory-kept", "tests-modified", "inventory-shrank", "asserts-decreased", "listing-failed", "git-failed",
    })]
    public void DocsDescribeTheProviderAndItsInputs(string file, string[] terms)
    {
        var text = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, file));
        Assert.All(terms, t => Assert.Contains(t, text));
    }
}
