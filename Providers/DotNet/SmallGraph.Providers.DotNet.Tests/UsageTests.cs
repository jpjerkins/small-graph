using System.Diagnostics;

namespace SmallGraph.Providers.DotNet.Tests;

/// <summary>Inputs, what is logged, and what the Step's command sees.</summary>
public class UsageTests
{
    [Theory]
    [InlineData("frobnicate")]
    [InlineData("CheckTests")]
    [InlineData]
    [InlineData("check-red", "extra")]
    public async Task UnknownSubcommand_IsRefused(params string[] args)
    {
        using var g = new DotNetEnv(repo: false);
        var git = new ScriptedGit();
        (await g.RunArgsAsync(args, git)).Refused();
        Assert.Empty(git.Calls);
    }

    private static DotNetEnv Complete()
    {
        var g = new DotNetEnv(repo: false);
        g.Vars["SMALL_GRAPH_WITH_COVERAGE_DIR"] = "cov";
        g.Vars["SMALL_GRAPH_WITH_MIN_LINE_RATE"] = "0.5";
        return g;
    }

    [Theory]
    [InlineData("check-tests", "SMALL_GRAPH_REPORT")]
    [InlineData("check-tests", "SMALL_GRAPH_WITH_COMMAND")]
    [InlineData("check-tests", "SMALL_GRAPH_WITH_COVERAGE_DIR")]
    [InlineData("check-tests", "SMALL_GRAPH_WITH_MIN_LINE_RATE")]
    [InlineData("check-red", "SMALL_GRAPH_REPORT")]
    [InlineData("check-red", "SMALL_GRAPH_WITH_COMMAND")]
    [InlineData("check-test-inventory", "SMALL_GRAPH_REPORT")]
    [InlineData("check-test-inventory", "SMALL_GRAPH_WITH_COMMAND")]
    public async Task MissingInput_IsNamed(string command, string variable)
    {
        using var g = Complete();
        g.Vars.Remove(variable);
        var r = await g.RunAsync(command, new ScriptedGit());
        r.Refused();
        Assert.Contains(variable, r.Error);
    }

    [Theory]
    [InlineData("check-tests", "SMALL_GRAPH_WITH_MIN_LINE_RATE", "lots")]
    [InlineData("check-test-inventory", "SMALL_GRAPH_WITH_FROZEN", "yes")]
    public async Task InvalidInput_IsNamed(string command, string variable, string value)
    {
        using var g = Complete();
        g.Vars[variable] = value;
        var r = await g.RunAsync(command, new ScriptedGit());
        r.Refused();
        Assert.Contains(variable, r.Error);
    }

    [Theory]
    [InlineData("check-tests")]
    [InlineData("check-red")]
    [InlineData("check-test-inventory")]
    public async Task ShellThatCannotStart_IsRefused(string command)
    {
        using var g = Complete();
        g.Vars["SMALL_GRAPH_WITH_TEST_NAME"] = "A.B";
        g.Vars["SMALL_GRAPH_WITH_EXPECTED_FAILURE"] = "boom";
        // no such folder: check-tests and the listing run in it; the scripted check-red worktree is never created
        var r = await g.RunAsync(command, new ScriptedGit(), folder: Path.Combine(g.Root, "absent"));
        r.Refused();
        Assert.Contains("/bin/sh", r.Error);
    }

    [Fact]
    public async Task StepCommandRunsThroughTheShell_AndIsLoggedWithItsOutput()
    {
        using var g = Complete();
        g.Command = "echo to-out; echo to-err >&2";
        var r = await g.RunAsync("check-tests");

        var lines = r.Output.Split('\n').ToList();
        var shown = lines.FindIndex(l => l.StartsWith("$ echo to-out; echo to-err >&2"));
        Assert.True(shown >= 0, r.Output);
        Assert.Contains("to-out", lines.Skip(shown + 1));
        Assert.Contains("to-err", lines.Skip(shown + 1));
    }

    private static Process Start(DotNetEnv g, string command)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "small-graph-dotnet");
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = g.Ws, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(command);
        foreach (var name in psi.Environment.Keys.Where(k => k.StartsWith("SMALL_GRAPH_")).ToList()) psi.Environment.Remove(name);
        foreach (var (name, value) in g.Vars) psi.Environment[name] = value;
        psi.Environment["UNRELATED"] = "kept";
        return Process.Start(psi)!;
    }

    private static async Task<(int Code, string Error)> FinishAsync(Process p)
    {
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await p.WaitForExitAsync(guard.Token); }
        catch (OperationCanceledException) { p.Kill(true); throw; }
        await output;
        return (p.ExitCode, await error);
    }

    [Theory]
    [InlineData("check-tests")]
    [InlineData("check-red")]
    [InlineData("check-test-inventory")]
    public async Task StepCommandDoesNotInheritTheProvidersInputs(string command)
    {
        using var g = new DotNetEnv();
        var seen = Path.Combine(g.Root, "env.txt");
        g.Command = $"env > '{seen}'";
        g.Vars["SMALL_GRAPH_WITH_COVERAGE_DIR"] = "cov";
        g.Vars["SMALL_GRAPH_WITH_MIN_LINE_RATE"] = "0.5";
        g.Vars["SMALL_GRAPH_WITH_TEST_NAME"] = "A.B";
        g.Vars["SMALL_GRAPH_WITH_EXPECTED_FAILURE"] = "boom";

        using var p = Start(g, command);
        var (_, error) = await FinishAsync(p);

        Assert.True(File.Exists(seen), error);
        var env = File.ReadAllLines(seen);
        Assert.Contains("UNRELATED=kept", env);
        Assert.DoesNotContain(env, l => l.StartsWith("SMALL_GRAPH_REPORT=") || l.StartsWith("SMALL_GRAPH_WITH_"));
        if (command == "check-red")
            Assert.Contains($"SMALL_GRAPH_CHECK_RED_RESULTS={Path.Combine(g.Job, "test-results")}", env);
    }

    /// <summary>A command that starts a child, records its pid and its own folder, then hangs.</summary>
    private static string Hang(DotNetEnv g) =>
        $"pwd -P > '{Path.Combine(g.Root, "where")}'\nsleep 30 &\necho $! > '{Path.Combine(g.Root, "child.pid")}'\nwait";

    private static async Task<int> ChildAsync(DotNetEnv g, Task run)
    {
        var file = Path.Combine(g.Root, "child.pid");
        for (var i = 0; i < 200 && !run.IsCompleted && !(File.Exists(file) && File.ReadAllText(file).EndsWith('\n')); i++) await Task.Delay(50);
        if (run.IsCompleted) await run;
        Assert.True(File.Exists(file), "the Step's command never started");
        return int.Parse(File.ReadAllText(file).Trim());
    }

    private static async Task AssertStoppedAsync(DotNetEnv g, int child)
    {
        for (var i = 0; i < 50 && DotNetEnv.IsAlive(child); i++) await Task.Delay(100);
        Assert.False(DotNetEnv.IsAlive(child), "the command's child is still running");
        Assert.False(File.Exists(g.ReportFile));
        Assert.Equal(1, g.Worktrees());
    }

    private static DotNetEnv Hanging()
    {
        var g = new DotNetEnv();
        g.Command = Hang(g);
        g.Vars["SMALL_GRAPH_WITH_COVERAGE_DIR"] = "cov";
        g.Vars["SMALL_GRAPH_WITH_MIN_LINE_RATE"] = "0.5";
        g.Vars["SMALL_GRAPH_WITH_TEST_NAME"] = "A.B";
        g.Vars["SMALL_GRAPH_WITH_EXPECTED_FAILURE"] = "boom";
        return g;
    }

    [Theory]
    [InlineData("check-tests")]
    [InlineData("check-red")]
    [InlineData("check-test-inventory")]
    public async Task Cancellation_StopsTheCommandAndItsChildren_AndRemovesTheWorktree(string command)
    {
        using var g = Hanging();
        using var cts = new CancellationTokenSource();
        var run = g.RunAsync(command, ct: cts.Token);
        var child = await ChildAsync(g, run);
        cts.Cancel();

        Assert.Equal(2, (await run.WaitAsync(TimeSpan.FromSeconds(20))).Code);
        await AssertStoppedAsync(g, child);
    }

    [Theory]
    [InlineData("check-red", "TERM")]
    [InlineData("check-test-inventory", "TERM")]
    [InlineData("check-red", "INT")]
    public async Task Signal_CancelsTheExecutable(string command, string signal)
    {
        using var g = Hanging();
        using var p = Start(g, command);
        var finished = FinishAsync(p);
        var child = await ChildAsync(g, finished);
        using (var kill = Process.Start("/bin/sh", ["-c", $"kill -{signal} {p.Id}"])) await kill.WaitForExitAsync();

        Assert.Equal(2, (await finished).Code);
        await AssertStoppedAsync(g, child);
    }

    [Fact]
    public void TheProjectsStandAlone()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "SmallFactory.slnx"))) root = root.Parent;
        var slnx = File.ReadAllText(Path.Combine(root!.FullName, "SmallFactory.slnx"));
        foreach (var name in new[] { "SmallGraph.Providers.DotNet", "SmallGraph.Providers.DotNet.Tests" })
        {
            var rel = $"Providers/DotNet/{name}/{name}.csproj";
            Assert.Contains(rel, slnx);
            var project = File.ReadAllText(Path.Combine(root.FullName, rel));
            Assert.DoesNotContain("SmallFactory", project);
            Assert.DoesNotContain("Providers.Git", project);
            if (name.EndsWith(".Tests")) Assert.Contains("coverlet.collector", project);
        }
        Assert.Equal("small-graph-dotnet", typeof(DotNetProvider).Assembly.GetName().Name);
    }
}
