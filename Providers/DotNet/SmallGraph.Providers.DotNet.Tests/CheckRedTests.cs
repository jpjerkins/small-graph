namespace SmallGraph.Providers.DotNet.Tests;

/// <summary>check-red: the named test must fail against the base, with the Run's tests overlaid in a disposable worktree.</summary>
public class CheckRedTests
{
    private static string Trx(string test = "A.B", string outcome = "Failed", string message = "boom") =>
        $"<TestRun><Results><UnitTestResult testName=\"{test}\" outcome=\"{outcome}\"><Output><ErrorInfo><Message>{message}</Message></ErrorInfo></Output></UnitTestResult></Results></TestRun>";

    private static string WriteTrx(string xml, int exit = 1) =>
        $"printf '%s' '{xml}' > \"$SMALL_GRAPH_CHECK_RED_RESULTS/r.trx\"\nexit {exit}";

    private static DotNetEnv Env(bool repo = true, string? command = null)
    {
        var g = new DotNetEnv(command ?? WriteTrx(Trx()), repo);
        g.Vars["SMALL_GRAPH_WITH_TEST_NAME"] = "A.B";
        g.Vars["SMALL_GRAPH_WITH_EXPECTED_FAILURE"] = "boom";
        return g;
    }

    /// <summary>A repository whose HEAD holds tests/Old.cs and tests/Keep.cs.</summary>
    private static DotNetEnv Repo()
    {
        var g = Env();
        g.Write("tests/Old.cs", "old");
        g.Write("tests/Keep.cs", "keep-v1");
        g.CommitAll("baseline tests");
        return g;
    }

    /// <summary>Runs check-red and returns the `path=content` lines of tests/ as its command saw them.</summary>
    private static async Task<string[]> SeenAsync(DotNetEnv g, string? baseCommit = null, IGit? git = null)
    {
        var seen = Path.Combine(g.Root, "seen.txt");
        g.Command = $"find tests -type f 2>/dev/null | LC_ALL=C sort | while read -r f; do echo \"$f=$(cat \"$f\")\"; done > '{seen}'\n" + WriteTrx(Trx());
        if (baseCommit is not null) g.Vars["SMALL_GRAPH_WITH_BASE_COMMIT"] = baseCommit;
        (await g.RunAsync("check-red", git)).Is("red-confirmed", 0);
        return File.ReadAllLines(seen);
    }

    [Fact]
    public async Task RedForTheExpectedReason_IsConfirmed_WithEvidenceBesideTheReport()
    {
        using var g = Repo();
        var head = g.Head();
        var r = await g.RunAsync("check-red");

        r.Is("red-confirmed", 0);
        Assert.Equal($"'A.B' failed against the base for the expected reason ('boom'); base commit {head}", r.Summary);
        Assert.False(r.Report!.Value.TryGetProperty("details", out _));
        Assert.True(File.Exists(Path.Combine(g.Job, "test-results", "r.trx")));
        Assert.Equal(1, g.Worktrees());
    }

    [Fact]
    public async Task ExplicitBase_OverlaysRepairedTestsOnTheBaseImplementation()
    {
        using var g = Env();
        g.Write("implementation.txt", "defective");
        g.CommitAll("Defective implementation");
        var baseline = g.Head();
        g.Write("implementation.txt", "fixed");
        g.CommitAll("Fixed implementation");
        var candidate = g.Head();
        g.Write("tests/repaired.txt", "repaired");
        g.Command = "test \"$(cat implementation.txt)\" = defective || exit 2\ntest \"$(cat tests/repaired.txt)\" = repaired || exit 3\n" + WriteTrx(Trx());
        g.Vars["SMALL_GRAPH_WITH_BASE_COMMIT"] = baseline;

        var r = await g.RunAsync("check-red");

        r.Is("red-confirmed", 0);
        Assert.Contains($"base commit {baseline}", r.Summary);
        Assert.Equal(candidate, g.Head());
        Assert.Equal(1, g.Worktrees());
    }

    [Fact]
    public async Task ExplicitBase_CopiesATestCommittedAfterItAndUnchangedSince()
    {
        using var g = Repo();
        var b = g.Head();
        g.Write("tests/A.cs", "added");
        g.CommitAll("add A");

        Assert.Equal(["tests/A.cs=added", "tests/Keep.cs=keep-v1", "tests/Old.cs=old"], await SeenAsync(g, b));
    }

    [Fact]
    public async Task ExplicitBase_CopiesATestModifiedInALaterCommit()
    {
        using var g = Repo();
        var b = g.Head();
        g.Write("tests/Keep.cs", "keep-v2");
        g.CommitAll("change Keep");

        Assert.Equal(["tests/Keep.cs=keep-v2", "tests/Old.cs=old"], await SeenAsync(g, b));
    }

    [Fact]
    public async Task ExplicitBase_DeletesATestRemovedInALaterCommit()
    {
        using var g = Repo();
        var b = g.Head();
        File.Delete(Path.Combine(g.Ws, "tests", "Old.cs"));
        g.CommitAll("delete Old");

        Assert.Equal(["tests/Keep.cs=keep-v1"], await SeenAsync(g, b));
    }

    [Fact]
    public async Task DefaultBase_DeletesATestRemovedFromTheWorkingTree()
    {
        using var g = Repo();
        File.Delete(Path.Combine(g.Ws, "tests", "Old.cs"));

        Assert.Equal(["tests/Keep.cs=keep-v1"], await SeenAsync(g));
    }

    [Fact]
    public async Task DefaultBase_DeletesATestWhoseRemovalIsStaged()
    {
        using var g = Repo();
        g.Git("rm", "-q", "tests/Old.cs");

        Assert.Equal(["tests/Keep.cs=keep-v1"], await SeenAsync(g));
    }

    [Fact]
    public async Task DefaultBase_CopiesANewTestThatIsAlreadyStaged()
    {
        using var g = Repo();
        g.Write("tests/Staged.cs", "staged");
        g.Git("add", "tests/Staged.cs");

        Assert.Equal(["tests/Keep.cs=keep-v1", "tests/Old.cs=old", "tests/Staged.cs=staged"], await SeenAsync(g));
    }

    [Fact]
    public async Task DefaultBase_StillCopiesModifiedAndUntrackedTests_AndNothingOutsideTests()
    {
        using var g = Repo();
        g.Write("tests/Keep.cs", "keep-v2");
        g.Write("tests/sub/New.cs", "new");
        g.Write("outside.txt", "x");

        Assert.Equal(["tests/Keep.cs=keep-v2", "tests/Old.cs=old", "tests/sub/New.cs=new"], await SeenAsync(g));
    }

    [Fact]
    public async Task TestProjectsOutsideTests_AreOverlaid_ButNotTheCodeBesideThem()
    {
        const string test = "Providers/X/X.Tests/t.txt", added = "Providers/X/X.Tests/New.txt", code = "Providers/X/X/impl.txt";
        using var g = Env(command: $"""
            test "$(cat {test})" = repaired || exit 2
            test "$(cat {added})" = new || exit 3
            test "$(cat {code})" = base || exit 4
            {WriteTrx(Trx())}
            """);
        g.Write(test, "defective");
        g.Write(code, "base");
        g.CommitAll("Defective test");
        g.Write(test, "repaired");
        g.Write(added, "new");
        g.Write(code, "changed");

        (await g.RunAsync("check-red")).Is("red-confirmed", 0);
    }

    [Fact]
    public async Task AListedFileAbsentFromBothWorkspaceAndBase_IsIgnored()
    {
        using var g = Repo();
        var b = g.Head();
        g.Write("tests/gone/Temp.cs", "temp");
        g.CommitAll("add Temp");
        File.Delete(Path.Combine(g.Ws, "tests", "gone", "Temp.cs")); // still listed by ls-files -m

        Assert.Equal(["tests/Keep.cs=keep-v1", "tests/Old.cs=old"], await SeenAsync(g, b));
    }

    [Fact]
    public async Task CopiesTheUnionOfTheDiffAgainstTheResolvedBaseAndTheUncommittedFiles()
    {
        using var g = Env(repo: false);
        g.Write("tests/both.cs", "1");
        g.Write("tests/diffed.cs", "2");
        g.Write("tests/loose.cs", "3");
        var git = new ScriptedGit(l =>
            l.StartsWith("diff ") ? ScriptedGit.Exit(0, "tests/both.cs\0tests/diffed.cs\0\0\n") :
            l.StartsWith("ls-files") ? ScriptedGit.Exit(0, "tests/both.cs\ntests/loose.cs\n") : null);

        var seen = await SeenAsync(g, git: git); // the scripted worktree holds only what check-red copies

        Assert.Equal(["tests/both.cs=1", "tests/diffed.cs=2", "tests/loose.cs=3"], seen);
        Assert.Contains(git.Calls, c => c.Dir == g.Ws && c.Line == "diff --name-only --no-renames --relative -z abc123 -- tests *.Tests/*");
        Assert.Contains(git.Calls, c => c.Dir == g.Ws && c.Line == "ls-files -m -o --exclude-standard -- tests *.Tests/*");
    }

    public static TheoryData<string, int, string> NotConfirmed() => new()
    {
        { Trx(test: "Other"), 1, "TRX results do not show that 'A.B' ran" },
        { Trx(outcome: "Passed"), 1, "'A.B' did not fail against the base implementation" },
        { Trx(), 0, "'A.B' did not fail against the base implementation" },
        { Trx(message: "other"), 1, "'A.B' failed against the base, but its error message lacks 'boom'" },
        { "<Nope />", 1, "invalid TRX test results: expected TestRun" },
    };

    [Theory]
    [MemberData(nameof(NotConfirmed))]
    public async Task AnythingElse_IsRedNotConfirmed(string trx, int exit, string summary)
    {
        using var g = Env(command: WriteTrx(trx, exit));
        var r = await g.RunAsync("check-red");

        r.Is("red-not-confirmed", 1);
        Assert.Equal(summary, r.Summary);
        Assert.Equal(1, g.Worktrees());
    }

    [Theory]
    [InlineData("SMALL_GRAPH_WITH_TEST_NAME")]
    [InlineData("SMALL_GRAPH_WITH_EXPECTED_FAILURE")]
    public async Task WithoutBothExpectations_IsRedNotConfirmed_AndRunsNothing(string missing)
    {
        using var g = Env(repo: false);
        g.Vars.Remove(missing);
        var git = new ScriptedGit();
        var r = await g.RunAsync("check-red", git);

        r.Is("red-not-confirmed", 1);
        Assert.Equal("CheckRed needs the exact test name and expected failure from diagnosis or the Flow", r.Summary);
        Assert.Empty(git.Calls);
    }

    [Fact]
    public async Task BaseThatIsNotItselfACommit_IsRedNotConfirmed()
    {
        using var g = Env();
        g.Git("tag", "-a", "v1", "-m", "v1");
        var tag = g.Git("rev-parse", "v1").Trim();
        g.Vars["SMALL_GRAPH_WITH_BASE_COMMIT"] = tag;
        var r = await g.RunAsync("check-red");

        r.Is("red-not-confirmed", 1);
        Assert.Equal($"CheckRed base_commit '{tag}' must identify a commit directly", r.Summary);
    }

    [Fact]
    public async Task UnknownBaseCommit_IsGitFailed()
    {
        using var g = Env();
        g.Vars["SMALL_GRAPH_WITH_BASE_COMMIT"] = new string('1', 40);
        var r = await g.RunAsync("check-red");

        r.Is("git-failed", 1);
        Assert.StartsWith("git rev-parse failed (exit 128): ", r.Summary);
    }

    [Theory]
    [InlineData("echo 'error CS0246: missing type'; exit 1", "(exit 1): error CS0246: missing type")]
    [InlineData("echo 'on stderr' >&2; exit 7", "(exit 7): on stderr")]
    [InlineData("printf '\\n  built nothing  \\n\\n'", "(exit 0): built nothing")]
    public async Task NoTrx_IsRefusedCarryingExitCodeAndOutput(string command, string rest)
    {
        using var g = Env(command: command);
        var r = await g.RunAsync("check-red");

        r.Refused();
        Assert.Contains("CheckRed produced no TRX test results " + rest, r.Error);
        Assert.Equal(1, g.Worktrees());
    }

    [Theory]
    [InlineData(500, false)]
    [InlineData(501, true)]
    public async Task NoTrx_KeepsTheLast500CharactersOfTheOutput(int length, bool cut)
    {
        var body = "A" + new string('x', length - 2) + "Z";
        using var g = Env(command: $"echo {body}; exit 1");
        var r = await g.RunAsync("check-red");

        r.Refused();
        Assert.Contains("CheckRed produced no TRX test results (exit 1): " + (cut ? "…" + body[^500..] : body), r.Error);
    }
}
