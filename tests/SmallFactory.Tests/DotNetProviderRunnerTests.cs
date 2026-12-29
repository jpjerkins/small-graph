using System.Diagnostics;
using System.Globalization;

namespace SmallFactory.Tests;

/// <summary>CheckTests, CheckRed and CheckTestInventory are run by launching `small-graph-dotnet`.</summary>
public class DotNetProviderRunnerTests
{
    public static readonly TheoryData<string, string> Actions = new()
    {
        { "CheckTests", "check-tests" }, { "CheckRed", "check-red" }, { "CheckTestInventory", "check-test-inventory" },
    };

    private sealed record Ran(JobResult R, string Output, string Result);

    private static Step Step(string action, TimeSpan? timeout = null) =>
        new(action, false, timeout ?? TimeSpan.FromMinutes(5), null, "true", action == "CheckTests" ? "cov" : null, action == "CheckTests" ? 0.8 : 0);

    private static string Report(string outcome, int exit, string details = "") =>
        $$"""printf '%s' '{"outcome":"{{outcome}}","summary":"S"{{details}}}' > "$SMALL_GRAPH_REPORT"; exit {{exit}}""";

    /// <summary>Runs one Step with <paramref name="fake"/> as the only provider on PATH (none when null).</summary>
    private static async Task<Ran> RunAsync(GitEnv g, string? fake, Step step, RedExpectation? diagnosed = null, CancellationToken ct = default)
    {
        var bin = Directory.CreateDirectory(Path.Combine(g.Root, "bin")).FullName;
        if (fake is not null)
        {
            var file = Path.Combine(bin, "small-graph-dotnet");
            File.WriteAllText(file, "#!/bin/sh\n" + fake + "\n");
            g.MakeExecutable(file);
        }
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fake is null ? bin : bin + Path.PathSeparator + path);
            using var journal = new Journal(Path.Combine(g.Root, "journal.jsonl"));
            var ctx = new JobContext(step, "4-job", g.JobDir, g.RunDir, g.Ws, Path.Combine(g.RunDir, "intent.md"),
                Path.Combine(g.JobDir, "changes.md"), journal, new GitCli(), new FileRunStore(g.Root), RedCheck: diagnosed);
            var r = await new DeterministicRunner().RunAsync(ctx, ct);
            string Read(string name) => File.Exists(Path.Combine(g.JobDir, name)) ? File.ReadAllText(Path.Combine(g.JobDir, name)) : "";
            return new Ran(r, Read("command-output.txt"), Read("result.md"));
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }
    }

    private const string Echo = """
        echo "args=$*"
        echo "cwd=$(pwd -P)"
        echo "report=$SMALL_GRAPH_REPORT"
        echo "command=$SMALL_GRAPH_WITH_COMMAND"
        echo "coverage=$SMALL_GRAPH_WITH_COVERAGE_DIR"
        echo "rate=$SMALL_GRAPH_WITH_MIN_LINE_RATE"
        echo "test=$SMALL_GRAPH_WITH_TEST_NAME"
        echo "expected=$SMALL_GRAPH_WITH_EXPECTED_FAILURE"
        echo "base=$SMALL_GRAPH_WITH_BASE_COMMIT"
        echo "frozen=$SMALL_GRAPH_WITH_FROZEN"
        echo on-stderr >&2
        """;

    private static string Value(Ran ran, string name) =>
        Assert.Single(ran.Output.Split('\n'), l => l.StartsWith(name + "="))[(name.Length + 1)..];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task LaunchesTheProviderFromPathInTheWorkspace(string action, string command)
    {
        using var g = new GitEnv(repo: false);
        var ran = await RunAsync(g, Echo + "\n" + Report("done", 0), Step(action));

        var done = GitEnv.Done(ran.R);
        Assert.Equal((Outcome.Pass, "S"), (done.Outcome, done.Summary));
        Assert.Equal(command, Value(ran, "args"));
        Assert.Equal(g.Ws, Value(ran, "cwd"));
        Assert.True(Path.IsPathRooted(Value(ran, "report")));
        Assert.Equal("true", Value(ran, "command"));
        Assert.Contains("on-stderr", ran.Output);
        Assert.Equal($"# {action}\n\n- Outcome: pass\n- Summary: S\n", ran.Result);
    }

    [Fact]
    public async Task CheckTests_PassesItsSettingsWithAnInvariantLineRate()
    {
        using var g = new GitEnv(repo: false);
        var old = CultureInfo.CurrentCulture;
        Ran ran;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            ran = await RunAsync(g, Echo + "\n" + Report("passed", 0), Step("CheckTests"));
        }
        finally { CultureInfo.CurrentCulture = old; }

        Assert.Equal("cov", Value(ran, "coverage"));
        Assert.Equal(0.8, double.Parse(Value(ran, "rate"), CultureInfo.InvariantCulture));
        Assert.DoesNotContain(",", Value(ran, "rate"));
    }

    [Theory]
    [InlineData(true, true, "Step.Test", "step fails")]
    [InlineData(true, false, "Step.Test", "step fails")]
    [InlineData(false, true, "Diag.Test", "diag fails")]
    [InlineData(false, false, "", "")]
    public async Task CheckRed_TheStepsExpectationWinsOverTheDiagnosedOne(bool onStep, bool onDiagnosis, string test, string expected)
    {
        using var g = new GitEnv(repo: false);
        var step = Step("CheckRed") with { ExpectedRed = onStep ? new RedExpectation("Step.Test", "step fails") : null };
        var ran = await RunAsync(g, Echo + "\n" + Report("red-confirmed", 0), step, onDiagnosis ? new RedExpectation("Diag.Test", "diag fails") : null);

        Assert.Equal(test, Value(ran, "test"));
        Assert.Equal(expected, Value(ran, "expected"));
        Assert.Equal("", Value(ran, "base"));
    }

    [Fact]
    public async Task CheckRed_PassesTheBaseCommit()
    {
        using var g = new GitEnv(repo: false);
        var step = Step("CheckRed") with { RedBaseCommit = new string('a', 40) };
        var ran = await RunAsync(g, Echo + "\n" + Report("red-confirmed", 0), step);

        Assert.Equal(new string('a', 40), Value(ran, "base"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckTestInventory_PassesFrozen(bool frozen)
    {
        using var g = new GitEnv(repo: false);
        var ran = await RunAsync(g, Echo + "\n" + Report("inventory-kept", 0), Step("CheckTestInventory") with { Frozen = frozen });

        if (frozen) Assert.Equal("true", Value(ran, "frozen"));
        else Assert.Contains(Value(ran, "frozen"), new[] { "", "false" });
    }

    [Theory]
    [InlineData("tests-failed", "test_command_failed")]
    [InlineData("tests-modified", "tests_modified")]
    [InlineData("inventory-shrank", "test_inventory_shrank")]
    [InlineData("asserts-decreased", "asserts_decreased")]
    [InlineData("coverage-low", null)]
    [InlineData("coverage-unknown", null)]
    [InlineData("red-not-confirmed", null)]
    [InlineData("listing-failed", null)]
    [InlineData("git-failed", null)]
    public async Task TheOutcomeSetsTheJobsReason_AndDetailsAreAppendedToTheResult(string outcome, string? reason)
    {
        using var g = new GitEnv(repo: false);
        var ran = await RunAsync(g, Report(outcome, 1, ",\"details\":\"- Command: `true`\\n\""), Step("CheckTests"));

        var done = GitEnv.Done(ran.R);
        Assert.Equal((Outcome.Fail, "S", reason), (done.Outcome, done.Summary, done.Reason));
        var line = reason is null ? "" : $"- Reason: {reason}\n";
        Assert.Equal($"# CheckTests\n\n- Outcome: fail\n- Summary: S\n{line}- Command: `true`\n", ran.Result);
    }

    public static TheoryData<string, string> Broken()
    {
        var data = new TheoryData<string, string>();
        foreach (var action in new[] { "CheckTests", "CheckRed", "CheckTestInventory" })
            foreach (var end in new[] { "exit 0", "exit 2", "echo 'not json' > \"$SMALL_GRAPH_REPORT\"; exit 1", Report("passed", 3) })
                data.Add(action, end);
        return data;
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task AnythingElse_IsARunnerFailureWithTheStderrTail(string action, string end)
    {
        using var g = new GitEnv(repo: false);
        var ran = await RunAsync(g, "echo on-stdout\necho LAST-WORDS >&2\n" + end, Step(action));

        Assert.True(ran.R.IsT1, ran.Result);
        Assert.Contains("small-graph-dotnet", ran.R.AsT1.Reason);
        Assert.Contains("LAST-WORDS", ran.R.AsT1.Reason);
        Assert.Contains("on-stdout", ran.Output);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task ProviderNotFound_NamesItAndTheInstallScript(string action, string command)
    {
        _ = command;
        using var g = new GitEnv(repo: false);
        var ran = await RunAsync(g, null, Step(action));

        Assert.True(ran.R.IsT1, ran.Result);
        Assert.Contains("small-graph-dotnet", ran.R.AsT1.Reason);
        Assert.Contains("scripts/install.sh", ran.R.AsT1.Reason);
    }

    private static string ChildFile(GitEnv g) => Path.Combine(g.Root, "child.pid");
    private static string TermFile(GitEnv g) => Path.Combine(g.Root, "got-term");

    /// <summary>A provider that on SIGTERM takes a second to clean up, then reports success.</summary>
    private static string CleansUp(GitEnv g) =>
        $"trap 'kill $c; sleep 1; echo done > \"{TermFile(g)}\"; {Report("passed", 0)}' TERM\nsleep 30 &\nc=$!\necho $c > '{ChildFile(g)}'\nwait";

    private static string IgnoresTerm(GitEnv g) => $"trap '' TERM\nsleep 60 &\necho $! > '{ChildFile(g)}'\nwait";

    private static async Task AssertChildStopped(GitEnv g)
    {
        var pid = int.Parse(File.ReadAllText(ChildFile(g)).Trim());
        for (var i = 0; i < 50 && ScriptEnv.IsAlive(pid); i++) await Task.Delay(100);
        Assert.False(ScriptEnv.IsAlive(pid), "the provider's child is still running");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimeoutOrCancellation_SendsSigtermAndWaitsForTheProvider(bool cancel)
    {
        using var g = new GitEnv(repo: false);
        using var cts = new CancellationTokenSource();
        if (cancel) cts.CancelAfter(TimeSpan.FromSeconds(1));
        var clock = Stopwatch.StartNew();

        var ran = await RunAsync(g, CleansUp(g), Step("CheckTests", cancel ? null : TimeSpan.FromSeconds(1.2)), ct: cts.Token);

        Assert.True(File.Exists(TermFile(g)), "the provider was not given time to clean up");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(9), $"took {clock.Elapsed}");
        if (cancel) Assert.True(ran.R.IsT2, ran.Result);
        else
        {
            Assert.True(ran.R.IsT1, ran.Result);
            Assert.Equal("timed out after 0.02 min", ran.R.AsT1.Reason);
        }
        await AssertChildStopped(g);
    }

    [Fact]
    public async Task ProviderStillRunningTenSecondsAfterSigterm_IsKilledWithItsChildren()
    {
        using var g = new GitEnv(repo: false);
        var clock = Stopwatch.StartNew();

        var ran = await RunAsync(g, IgnoresTerm(g), Step("CheckRed", TimeSpan.FromSeconds(1.2)));

        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30));
        Assert.True(ran.R.IsT1, ran.Result);
        Assert.Equal("timed out after 0.02 min", ran.R.AsT1.Reason);
        await AssertChildStopped(g);
    }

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
