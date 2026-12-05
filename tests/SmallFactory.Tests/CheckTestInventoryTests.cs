using System.Text.RegularExpressions;
using SmallFactory;

namespace SmallFactory.Tests;

public class CheckTestInventoryLoaderTests
{
    private static Flow Load(string yaml)
    {
        using var env = new TestEnv();
        File.WriteAllText(Path.Combine(env.FlowDir, "policy.json"), "[]");
        env.WriteFlow(yaml);
        return FlowLoader.Load(env.FlowFile);
    }

    private static string LoadError(string steps) =>
        Assert.Throws<InvalidFlowException>(() => Load("name: x\nsteps:\n" + steps)).Message;

    [Fact]
    public void CommandAloneGivesDeterministicStepWithDefaults()
    {
        var s = Load("name: x\nsteps:\n  - action: CheckTestInventory\n    command: echo hi\n").Steps.Single();
        Assert.Equal("CheckTestInventory", FlowActions.CheckTestInventory);
        Assert.Equal(FlowActions.CheckTestInventory, s.Action);
        Assert.Equal("echo hi", s.Command);
        Assert.False(s.Agentic);
        Assert.Equal(TimeSpan.FromMinutes(15), s.Timeout);
        Assert.False(s.Frozen);
    }

    [Fact]
    public void OptionalKeysAreAccepted()
    {
        var s = Load("name: x\npolicy: policy.json\nsteps:\n  - action: CheckTestInventory\n    command: echo hi\n    id: inv\n    timeout_minutes: 2\n    route_on: [fail]\n    frozen: true\n").Steps.Single();
        Assert.Equal("inv", s.Id);
        Assert.Equal(TimeSpan.FromMinutes(2), s.Timeout);
        Assert.Equal([Outcome.Fail], s.RouteOn!);
        Assert.True(s.Frozen);
    }

    [Theory]
    [InlineData("", "command")]
    [InlineData("    command: '  '\n", "command")]
    [InlineData("    command: echo hi\n    coverage_dir: cov\n", "coverage_dir")]
    [InlineData("    command: echo hi\n    min_line_rate: 0.5\n", "min_line_rate")]
    [InlineData("    command: echo hi\n    test_name: A.B\n", "test_name")]
    [InlineData("    command: echo hi\n    expected_failure: boom\n", "expected_failure")]
    [InlineData("    command: echo hi\n    base_commit: '0123456789012345678901234567890123456789'\n", "base_commit")]
    public void MissingCommandAndForeignKeysAreRejected(string keys, string named)
    {
        var m = LoadError("  - action: CheckTestInventory\n" + keys);
        Assert.DoesNotContain("unknown action", m);
        Assert.Contains(named, m);
    }

    [Theory]
    [InlineData("  - action: CheckTests\n    command: echo hi\n    coverage_dir: cov\n    min_line_rate: 0.5\n")]
    [InlineData("  - action: CheckRed\n    command: echo hi\n")]
    [InlineData("  - action: Commit\n")]
    [InlineData("  - action: AwaitApproval\n")]
    [InlineData("  - action: /write-tests\n")]
    public void FrozenIsRejectedOnOtherActions(string step)
    {
        foreach (var value in new[] { "true", "false" })
        {
            var m = LoadError(step + $"    frozen: {value}\n");
            Assert.Contains("frozen", m);
            Assert.Contains("CheckTestInventory", m);
        }
    }

    [Fact]
    public void UnknownActionMessageListsCheckTestInventoryAmongDeterministicActions()
    {
        var m = LoadError("  - action: Whatever\n");
        Assert.Contains("unknown action 'Whatever'", m);
        var at = m.IndexOf("deterministic Actions are", StringComparison.Ordinal);
        Assert.True(at >= 0, m);
        Assert.Contains("CheckTestInventory", m[at..]);
    }
}

public class CheckTestInventoryRunTests
{
    private const string Data = "tests/fixtures/data.txt";

    /// <summary>A git workspace whose "test listing" is the committed list.txt, driven through the CLI with a one-step Flow.</summary>
    private sealed class Inv : IDisposable
    {
        public GitEnv G { get; } = new();
        public TestEnv Env { get; } = new();
        public int Code;
        public string Text = "";

        /// <summary>The workspace path as the shell's `pwd -P` prints it.</summary>
        public string RealWs => GitEnv.Git(G.Ws, "rev-parse", "--show-toplevel").Trim();
        public string Log => Path.Combine(Env.Root, "log.txt");
        public Dictionary<object, object> Job => Env.Jobs().Single();
        public string Status => (string)Job["status"];
        public string? Outcome => Job.GetValueOrDefault("outcome") as string;
        public string? Reason => Job.GetValueOrDefault("reason") as string;
        public string Summary => (string)Job["summary"];
        public string JobDir => Path.Combine(Env.RunDir, "jobs", "1-checktestinventory");
        public string JobFile(string name) => File.ReadAllText(Path.Combine(JobDir, name));
        public string[] Keys(string name) => JobFile(name).Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToArray();
        public string[] EvidenceLines => (Summary + "\n" + JobFile("result.md")).Split('\n');
        public string Evidence => string.Join('\n', EvidenceLines);
        public int Worktrees => GitEnv.Git(G.Ws, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;

        public void Commit(params (string Path, string Text)[] files)
        {
            foreach (var (path, text) in files)
            {
                G.Write(path, text);
                GitEnv.Git(G.Ws, "add", "-f", path);
            }
            GitEnv.Git(G.Ws, "commit", "-qm", "base");
        }

        public async Task RunAsync(string command = "cat list.txt", string keys = "", CancellationToken ct = default)
        {
            Env.WriteFlow($"name: inv\nsteps:\n  - action: CheckTestInventory\n    command: '{command.Replace("'", "''")}'\n{keys}");
            var (code, o, e) = await Env.RunAsync(["run", "--flow", Env.FlowFile, "--intent", Env.Intent, "--workspace", G.Ws, "--runs-dir", Env.RunsDir], ct);
            Code = code;
            Text = o + e;
            Assert.True(Directory.Exists(Env.RunsDir), Text);
        }

        public void AssertPass()
        {
            Assert.True(Code == 0, Text);
            Assert.Equal("pass", Outcome);
        }

        public void AssertFail(string? reason)
        {
            Assert.True(Code == 1, Text);
            Assert.Equal("completed", Status);
            Assert.Equal("fail", Outcome);
            Assert.True(Reason == reason, $"reason: {Reason ?? "(none)"}, expected {reason ?? "(none)"}\n{Text}");
        }

        /// <summary>Some evidence line mentions <paramref name="key"/> together with the number <paramref name="count"/>.</summary>
        public void AssertMissing(string key, int count) =>
            Assert.True(EvidenceLines.Any(l => l.Contains(key) && HasNumber(l.Replace(key, ""), count)), $"no line names {key} missing {count}:\n{Evidence}");

        public void AssertAssertCounts(int before, int after)
        {
            var lines = string.Join('\n', EvidenceLines.Where(l => l.Contains("assert", StringComparison.OrdinalIgnoreCase)));
            Assert.True(HasNumber(lines, before) && HasNumber(lines, after), $"Assert. counts {before} and {after} not in:\n{Evidence}");
        }

        public void Dispose() { G.Dispose(); Env.Dispose(); }
    }

    private static bool HasNumber(string text, int n) => Regex.IsMatch(text, $@"\b{n}\b");

    /// <summary>Output shaped like `dotnet test --list-tests`.</summary>
    private static string Listing(params string[] names) => "The following Tests are available:\n" + string.Concat(names.Select(n => $"    {n}\n"));

    private static string Asserts(int n) => string.Concat(Enumerable.Repeat("Assert.True(x);\n", n));

    /// <summary>13 occurrences on 5 lines.</summary>
    private static readonly string Thirteen = string.Concat(Enumerable.Repeat("Assert.A(); Assert.B(); Assert.C();\n", 4)) + "Assert.D();\n";

    // ---- listing and keys ----

    [Theory]
    [InlineData("SmallFactory.Tests.RunTests.Run_Starts", "Run_Starts")]
    [InlineData("""A.B.C.Resume_IsRefused(status: "partial", by: "Dana")""", """Resume_IsRefused(status: "partial", by: "Dana")""")]
    [InlineData("""X.Y.Method(path: "a.b.c")""", """Method(path: "a.b.c")""")]
    public async Task ListedLineBecomesKey(string line, string key)
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing(line)));
        await i.RunAsync();
        i.AssertPass();
        Assert.Equal([key], i.Keys("base-tests.txt"));
        Assert.Equal([key], i.Keys("change-tests.txt"));
    }

    [Fact]
    public async Task OnlyLinesStartingWithFourSpacesAreTests_AndJobDirHoldsListsAndBothOutputs()
    {
        using var i = new Inv();
        const string noise = "Build succeeded.\n  Two.Space.Indent\nUn.Indented.Name\n";
        i.Commit(("list.txt", "base-output-marker\n" + noise + Listing("N.C.Alpha", "N.C.Beta")));
        i.G.Write("list.txt", "change-output-marker\n" + noise + Listing("N.D.Alpha", "N.D.Gamma"));
        await i.RunAsync();
        i.AssertFail("test_inventory_shrank");
        Assert.Equal(["Alpha", "Beta"], i.Keys("base-tests.txt"));
        Assert.Equal(["Alpha", "Gamma"], i.Keys("change-tests.txt"));
        var output = i.JobFile("command-output.txt");
        Assert.Contains("base-output-marker", output);
        Assert.Contains("change-output-marker", output);
    }

    [Theory]
    [InlineData("N.A.Foo;N.A.Bar", "N.B.Bar;N.B.Foo", null, 0)]
    [InlineData("N.A.Foo;N.B.Foo", "N.A.Foo", "Foo", 1)]
    [InlineData("N.A.Foo", "N.A.Foo;N.A.Baz", null, 0)]
    [InlineData("N.A.Foo;N.B.Foo", "N.A.Foo;N.C.Foo", null, 0)]
    [InlineData("N.A.M(x: 1);N.A.M(x: 2)", "N.A.M(x: 1);N.B.M(x: 1)", "M(x: 2)", 1)]
    [InlineData("N.A.Foo", "", "Foo", 1)]
    public async Task ListsAreComparedAsMultisetsOfKeys(string before, string after, string? missing, int count)
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing(before.Split(';'))));
        i.G.Write("list.txt", Listing(after.Split(';', StringSplitOptions.RemoveEmptyEntries)));
        await i.RunAsync();
        if (missing is null) { i.AssertPass(); return; }
        i.AssertFail("test_inventory_shrank");
        i.AssertMissing(missing, count);
    }

    [Fact]
    public async Task EveryMissingKeyIsNamedWithItsMissingCount()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.AlphaGone", "B.AlphaGone", "C.AlphaGone", "D.AlphaGone", "A.BetaGone", "B.BetaGone", "A.Kept")));
        i.G.Write("list.txt", Listing("A.AlphaGone", "A.Kept"));
        await i.RunAsync();
        i.AssertFail("test_inventory_shrank");
        i.AssertMissing("AlphaGone", 3);
        i.AssertMissing("BetaGone", 2);
    }

    // ---- base and change trees ----

    [Fact]
    public async Task BaseRunsInCleanDetachedWorktreeAtHead_ChangeRunsInWorkspace()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")), ("marker.txt", "committed"));
        i.G.Write("marker.txt", "modified");
        i.G.Write("untracked.txt", "u");
        var script = i.Env.Script("list.sh",
            $"echo \"$(pwd -P)|$(git rev-parse --abbrev-ref HEAD)|$(git rev-parse HEAD)|$(cat marker.txt)|$(test -e untracked.txt && echo yes || echo no)\" >> '{i.Log}'\ncat list.txt");
        var head = i.G.Head();
        await i.RunAsync($"sh '{script}'");
        i.AssertPass();
        var runs = File.ReadAllLines(i.Log).Select(l => l.Split('|')).ToList();
        Assert.Equal(2, runs.Count);
        var change = Assert.Single(runs, r => r[0] == i.RealWs);
        var baseRun = Assert.Single(runs, r => r[0] != i.RealWs);
        Assert.Equal(["main", head, "modified", "yes"], change[1..]);
        Assert.Equal(["HEAD", head, "committed", "no"], baseRun[1..]);
        Assert.False(Directory.Exists(baseRun[0]));
        Assert.Equal(1, i.Worktrees);
        Assert.Equal("modified", File.ReadAllText(Path.Combine(i.G.Ws, "marker.txt")));
    }

    [Theory]
    [InlineData("pass", "", 0)]
    [InlineData("fail", "", 1)]
    [InlineData("nonzero", "exit 3", 1)]
    [InlineData("timeout", "sleep 30", 2)]
    public async Task BaseWorktreeIsRemovedWhateverTheResult(string mode, string inBase, int exit)
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")));
        if (mode == "fail") i.G.Write("list.txt", Listing("A.Other"));
        var script = i.Env.Script("list.sh", $"pwd -P >> '{i.Log}'\nif [ \"$(pwd -P)\" != '{i.RealWs}' ]; then :\n{inBase}\nfi\ncat list.txt");
        await i.RunAsync($"sh '{script}'", mode == "timeout" ? "    timeout_minutes: 0.02\n" : "");
        Assert.True(i.Code == exit, i.Text);
        var baseDir = Assert.Single(File.ReadAllLines(i.Log), d => d != i.RealWs);
        Assert.False(Directory.Exists(baseDir));
        Assert.Equal(1, i.Worktrees);
    }

    // ---- command problems ----

    [Fact]
    public async Task NonZeroExitInBaseOnly_FailsWithoutReason()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")));
        i.G.Write("needed.txt", "untracked, so absent at the base");
        await i.RunAsync("test -f needed.txt || exit 37; cat list.txt");
        i.AssertFail(null);
        Assert.Contains("base", i.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.True(HasNumber(i.Summary, 37), i.Summary);
    }

    [Fact]
    public async Task NonZeroExitInChangeOnly_FailsWithoutReason()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")));
        i.G.Write("poison.txt", "untracked, so only in the workspace");
        await i.RunAsync("cat list.txt; test ! -f poison.txt || exit 41");
        i.AssertFail(null);
        Assert.Matches("(?i)change|workspace", i.Summary);
        Assert.True(HasNumber(i.Summary, 41), i.Summary);
    }

    [Fact]
    public async Task EmptyBaseList_FailsWithoutReason()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing()));
        i.G.Write("list.txt", Listing("A.Foo"));
        await i.RunAsync();
        i.AssertFail(null);
        Assert.Contains("base", i.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("!=")] // hangs in the base tree
    [InlineData("=")] // hangs in the workspace
    public async Task Timeout_IsFailedExecutionStatus(string where)
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")));
        await i.RunAsync($"if [ \"$(pwd -P)\" {where} '{i.RealWs}' ]; then sleep 30; fi; cat list.txt", "    timeout_minutes: 0.02\n");
        Assert.True(i.Code == 2, i.Text);
        Assert.Equal("failed", i.Status);
        Assert.Null(i.Outcome);
        Assert.Contains("timed out", i.Reason);
        Assert.Equal(1, i.Worktrees);
    }

    [Fact]
    public async Task Cancellation_IsInterrupted()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")));
        using var cts = new CancellationTokenSource();
        var run = i.RunAsync($"echo started >> '{i.Log}'; sleep 30", ct: cts.Token);
        while (!File.Exists(i.Log) && !run.IsCompleted) await Task.Delay(50);
        cts.Cancel();
        await run;
        Assert.True(i.Code == 130, i.Text);
        Assert.Equal("interrupted", i.Status);
        Assert.Equal(1, i.Worktrees);
    }

    // ---- Assert. counts ----

    [Fact]
    public async Task FewerAssertOccurrences_FailsEvenWithMoreLines_AndIgnoresOtherPlaces()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")), ("tests/P/A.cs", Thirteen));
        i.G.Write("tests/P/A.cs", Asserts(11) + "// Assert Assertion(x)\n");
        foreach (var elsewhere in new[] { "tests/P/bin/B.cs", "tests/P/obj/O.cs", "tests/P/notes.txt", "src/S.cs", "Root.cs" })
            i.G.Write(elsewhere, Asserts(5));
        await i.RunAsync();
        i.AssertFail("asserts_decreased");
        i.AssertAssertCounts(13, 11);
    }

    [Fact]
    public async Task RemovingAssertsOutsideCountedFiles_Passes()
    {
        using var i = new Inv();
        string[] elsewhere = ["tests/P/bin/B.cs", "tests/P/obj/O.cs", "tests/P/notes.txt", "src/S.cs"];
        i.Commit([("list.txt", Listing("A.Foo")), ("tests/P/A.cs", Asserts(3)), .. elsewhere.Select(p => (p, Asserts(5)))]);
        foreach (var p in elsewhere) File.Delete(Path.Combine(i.G.Ws, p));
        await i.RunAsync();
        i.AssertPass();
    }

    [Fact]
    public async Task UntrackedNewTestFilesCount()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")), ("tests/P/A.cs", Asserts(13)));
        i.G.Write("tests/P/A.cs", Asserts(2));
        i.G.Write("tests/P/Sub/New.cs", Asserts(11));
        await i.RunAsync();
        i.AssertPass();
        i.AssertAssertCounts(13, 13);
    }

    // ---- frozen ----

    private static void Change(Inv i, string how)
    {
        var path = Path.Combine(i.G.Ws, Data);
        switch (how)
        {
            case "modified": i.G.Write(Data, "edited\n"); break;
            case "staged": i.G.Write(Data, "edited\n"); GitEnv.Git(i.G.Ws, "add", Data); break;
            case "deleted": File.Delete(path); break;
            case "git mv": GitEnv.Git(i.G.Ws, "mv", Data, "tests/fixtures/moved.txt"); break;
            case "mv": File.Move(path, Path.Combine(i.G.Ws, "tests/fixtures/moved.txt")); break;
            case "untracked new": i.G.Write("tests/New.cs", "new\n"); break;
            case "staged new": i.G.Write("tests/New.cs", "new\n"); GitEnv.Git(i.G.Ws, "add", "tests/New.cs"); break;
            case "outside tests": i.G.Write("src/app.txt", "edited\n"); File.Delete(Path.Combine(i.G.Ws, "a.txt")); break;
            default: throw new ArgumentException(how);
        }
    }

    private static Inv Frozen()
    {
        var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")), (Data, "one\ntwo\nthree\n"), ("src/app.txt", "app\n"));
        return i;
    }

    [Theory]
    [InlineData("modified")]
    [InlineData("staged")]
    [InlineData("deleted")]
    [InlineData("git mv")]
    [InlineData("mv")]
    public async Task Frozen_RejectsChangesToTrackedTestFiles(string how)
    {
        using var i = Frozen();
        Change(i, how);
        await i.RunAsync(keys: "    frozen: true\n");
        i.AssertFail("tests_modified");
        Assert.Contains(Data, i.Evidence);
    }

    [Theory]
    [InlineData("untracked new", "    frozen: true\n")]
    [InlineData("staged new", "    frozen: true\n")]
    [InlineData("outside tests", "    frozen: true\n")]
    [InlineData("modified", "")]
    [InlineData("modified", "    frozen: false\n")]
    [InlineData("deleted", "")]
    public async Task AllowedChangesPass(string how, string keys)
    {
        using var i = Frozen();
        Change(i, how);
        await i.RunAsync(keys: keys);
        i.AssertPass();
    }

    [Fact]
    public async Task FrozenSurvivesAnApprovalPause()
    {
        using var g = new GitRunEnv();
        Directory.CreateDirectory(Path.Combine(g.Ws, "tests"));
        File.WriteAllText(Path.Combine(g.Ws, "tests", "data.txt"), "one\n");
        File.WriteAllText(Path.Combine(g.Ws, "list.txt"), Listing("A.Foo"));
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-qm", "tests");
        GitEnv.Git(g.Ws, "push", "-q", "origin", "main");
        g.Harness("echo edited > tests/data.txt");
        g.Env.WriteFlow("name: gate\nsteps:\n  - action: MoveToWorktree\n  - action: AwaitApproval\n  - action: /write-tests\n  - action: CheckTestInventory\n    command: cat list.txt\n    frozen: true\n");
        var (_, o, e) = await g.Env.RunAsync();
        Assert.True(Directory.Exists(g.Env.RunsDir), o + e);

        var (code, output, error) = await g.Env.RunAsync(["approve", g.RunId, "--runs-dir", g.Env.RunsDir, "--harness", g.Env.Harness]);

        Assert.True(code == 1, output + error);
        Assert.Equal("tests_modified", g.Env.Jobs()[^1]["reason"]);
    }

    // ---- result ----

    [Fact]
    public async Task PassSummaryGivesTestAndAssertCounts()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing([.. Enumerable.Range(0, 7).Select(n => $"A.T{n}")])), ("tests/A.cs", Asserts(13)));
        i.G.Write("list.txt", Listing([.. Enumerable.Range(0, 9).Select(n => $"A.T{n}")]));
        i.G.Write("tests/A.cs", Asserts(17));
        await i.RunAsync();
        i.AssertPass();
        Assert.Null(i.Reason);
        foreach (var n in new[] { 7, 9, 13, 17 })
            Assert.True(HasNumber(i.Summary, n), $"{n} not in summary: {i.Summary}");
    }

    [Theory]
    [InlineData("    frozen: true\n", "tests_modified")]
    [InlineData("", "test_inventory_shrank")]
    public async Task EveryApplicableFailureIsReported_ReasonIsTheFirst(string keys, string reason)
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Kept", "A.VanishedTest", "B.VanishedTest")), ("tests/P/A.cs", Asserts(13)));
        i.G.Write("list.txt", Listing("A.Kept"));
        i.G.Write("tests/P/A.cs", Asserts(11));
        await i.RunAsync(keys: keys);
        i.AssertFail(reason);
        i.AssertMissing("VanishedTest", 2);
        i.AssertAssertCounts(13, 11);
        if (reason == "tests_modified") Assert.Contains("tests/P/A.cs", i.Evidence);
    }
}
