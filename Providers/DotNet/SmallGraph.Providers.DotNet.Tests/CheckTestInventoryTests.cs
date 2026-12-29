using System.Text.RegularExpressions;

namespace SmallGraph.Providers.DotNet.Tests;

/// <summary>check-test-inventory, with a committed list.txt standing in for the test listing.</summary>
public class CheckTestInventoryTests
{
    private const string Data = "tests/fixtures/data.txt";

    private sealed class Inv : IDisposable
    {
        public DotNetEnv G { get; } = new();
        public Ran R = null!;

        /// <summary>The workspace path as the shell's `pwd -P` prints it.</summary>
        public string RealWs => G.Git("rev-parse", "--show-toplevel").Trim();
        public string Log => Path.Combine(G.Root, "log.txt");
        public string Summary => R.Summary;
        public string JobFile(string name) => G.JobFile(name);
        public string[] Keys(string name) => JobFile(name).Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToArray();
        public string[] EvidenceLines => (Summary + "\n" + R.Details).Split('\n');
        public string Evidence => string.Join('\n', EvidenceLines);
        public int Worktrees => G.Worktrees();

        public void Commit(params (string Path, string Text)[] files)
        {
            foreach (var (path, text) in files)
            {
                G.Write(path, text);
                G.Git("add", "-f", path);
            }
            G.Git("commit", "-qm", "base");
        }

        public async Task RunAsync(string command = "cat list.txt", string keys = "")
        {
            G.Command = command;
            if (keys != "") G.Vars["SMALL_GRAPH_WITH_FROZEN"] = keys;
            R = await G.RunAsync("check-test-inventory");
        }

        public void AssertPass() => R.Is("inventory-kept", 0);

        public void AssertFail(string outcome) => R.Is(outcome, 1);

        /// <summary>Some evidence line mentions <paramref name="key"/> together with the number <paramref name="count"/>.</summary>
        public void AssertMissing(string key, int count) =>
            Assert.True(EvidenceLines.Any(l => l.Contains(key) && HasNumber(l.Replace(key, ""), count)), $"no line names {key} missing {count}:\n{Evidence}");

        public void AssertAssertCounts(int before, int after)
        {
            var lines = string.Join('\n', EvidenceLines.Where(l => l.Contains("assert", StringComparison.OrdinalIgnoreCase)));
            Assert.True(HasNumber(lines, before) && HasNumber(lines, after), $"Assert. counts {before} and {after} not in:\n{Evidence}");
        }

        public void Dispose() => G.Dispose();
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
        i.AssertFail("inventory-shrank");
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
        i.AssertFail("inventory-shrank");
        i.AssertMissing(missing, count);
    }

    [Fact]
    public async Task EveryMissingKeyIsNamedWithItsMissingCount()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.AlphaGone", "B.AlphaGone", "C.AlphaGone", "D.AlphaGone", "A.BetaGone", "B.BetaGone", "A.Kept")));
        i.G.Write("list.txt", Listing("A.AlphaGone", "A.Kept"));
        await i.RunAsync();
        i.AssertFail("inventory-shrank");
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
        var script = i.G.Script("list.sh",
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
    [InlineData("pass", "")]
    [InlineData("fail", "")]
    [InlineData("nonzero", "exit 3")]
    public async Task BaseWorktreeIsRemovedWhateverTheResult(string mode, string inBase)
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")));
        if (mode == "fail") i.G.Write("list.txt", Listing("A.Other"));
        var script = i.G.Script("list.sh", $"pwd -P >> '{i.Log}'\nif [ \"$(pwd -P)\" != '{i.RealWs}' ]; then :\n{inBase}\nfi\ncat list.txt");
        await i.RunAsync($"sh '{script}'");
        Assert.True(i.R.Code == (mode == "pass" ? 0 : 1), i.R.Error + i.R.Output);
        var baseDir = Assert.Single(File.ReadAllLines(i.Log), d => d != i.RealWs);
        Assert.False(Directory.Exists(baseDir));
        Assert.Equal(1, i.Worktrees);
    }

    // ---- command problems ----

    [Fact]
    public async Task NonZeroExitInBaseOnly_IsListingFailed()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")));
        i.G.Write("needed.txt", "untracked, so absent at the base");
        await i.RunAsync("test -f needed.txt || exit 37; cat list.txt");
        i.AssertFail("listing-failed");
        Assert.Contains("base", i.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.True(HasNumber(i.Summary, 37), i.Summary);
    }

    [Fact]
    public async Task NonZeroExitInChangeOnly_IsListingFailed()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo")));
        i.G.Write("poison.txt", "untracked, so only in the workspace");
        await i.RunAsync("cat list.txt; test ! -f poison.txt || exit 41");
        i.AssertFail("listing-failed");
        Assert.Matches("(?i)change|workspace", i.Summary);
        Assert.True(HasNumber(i.Summary, 41), i.Summary);
    }

    [Fact]
    public async Task EmptyBaseList_IsListingFailed()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing()));
        i.G.Write("list.txt", Listing("A.Foo"));
        await i.RunAsync();
        i.AssertFail("listing-failed");
        Assert.Contains("base", i.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Details_HoldTheCommandCountsAndSections()
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Foo", "A.Bar")));
        i.G.Write("list.txt", Listing("A.Foo"));
        await i.RunAsync();
        Assert.Equal("- Command: `cat list.txt`\n- tests: base 2, change 1\n- Assert. count: base 0, change 0\n\n## Missing tests\n\n- Bar: missing 1\n", i.R.Details);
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
        i.AssertFail("asserts-decreased");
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
            case "staged": i.G.Write(Data, "edited\n"); i.G.Git("add", Data); break;
            case "deleted": File.Delete(path); break;
            case "git mv": i.G.Git("mv", Data, "tests/fixtures/moved.txt"); break;
            case "mv": File.Move(path, Path.Combine(i.G.Ws, "tests/fixtures/moved.txt")); break;
            case "untracked new": i.G.Write("tests/New.cs", "new\n"); break;
            case "staged new": i.G.Write("tests/New.cs", "new\n"); i.G.Git("add", "tests/New.cs"); break;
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
        await i.RunAsync(keys: "true");
        i.AssertFail("tests-modified");
        Assert.Contains(Data, i.Evidence);
    }

    [Theory]
    [InlineData("untracked new", "true")]
    [InlineData("staged new", "true")]
    [InlineData("outside tests", "true")]
    [InlineData("modified", "")]
    [InlineData("modified", "false")]
    [InlineData("deleted", "")]
    public async Task AllowedChangesPass(string how, string keys)
    {
        using var i = Frozen();
        Change(i, how);
        await i.RunAsync(keys: keys);
        i.AssertPass();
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
                foreach (var n in new[] { 7, 9, 13, 17 })
            Assert.True(HasNumber(i.Summary, n), $"{n} not in summary: {i.Summary}");
    }

    [Theory]
    [InlineData("true", "tests-modified")]
    [InlineData("", "inventory-shrank")]
    public async Task EveryApplicableFailureIsReported_ReasonIsTheFirst(string keys, string reason)
    {
        using var i = new Inv();
        i.Commit(("list.txt", Listing("A.Kept", "A.VanishedTest", "B.VanishedTest")), ("tests/P/A.cs", Asserts(13)));
        i.G.Write("list.txt", Listing("A.Kept"));
        i.G.Write("tests/P/A.cs", Asserts(11));
        await i.RunAsync(keys: keys);
        i.AssertFail(reason);
        Assert.Contains("test key(s) missing", i.Summary);
        Assert.Contains("Assert. count decreased", i.Summary);
        if (keys != "") Assert.Contains("tracked test file(s) modified", i.Summary);
        i.AssertMissing("VanishedTest", 2);
        i.AssertAssertCounts(13, 11);
        if (reason == "tests-modified") Assert.Contains("tests/P/A.cs", i.Evidence);
    }
}
