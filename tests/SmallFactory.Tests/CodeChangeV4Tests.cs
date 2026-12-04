namespace SmallFactory.Tests;

/// <summary>
/// The shipped <c>code-change-v4</c> Flow. Conventions these tests fix (the Intent leaves them open):
/// <list type="bullet">
/// <item>each new prompt file starts with the heading <c># /name</c>;</item>
/// <item>the policy shipped next to the Flow routes these (action, outcome, reason) triples: <c>/pass-tests-v2</c> fail <c>suspected_test_defect</c>,
/// <c>CheckTests</c> fail <c>test_command_failed</c>, <c>/verify-v2</c> fail <c>test_defect</c> to diagnosis; <c>/diagnose-test-failure</c> pass
/// <c>test_defect</c> to test repair and pass <c>implementation_defect</c> to one retry of <c>/pass-tests-v2</c>; anything else is unresolved;</item>
/// <item>tests and fixtures live under <c>tests/</c>; "changed by this Run" means added or modified there since the Run's base commit;</item>
/// <item><c>CheckRed</c> runs <c>command</c> in a disposable workspace made from the base commit with the Run-changed tests overlaid.
/// It checks the outcome and error message of the diagnosed test case in the command's TRX results;</item>
/// <item>the optional pause is an <c>AwaitApproval</c> step in the main steps between <c>Commit</c> and <c>MergeToMain</c>, taken only after recovery changed the candidate.</item>
/// </list>
/// The scripted "project" is: tests/t.txt must contain GOOD, tests/fixtures/f.txt must not contain BAD, src/impl.txt must exist.
/// </summary>
public partial class CodeChangeV4Tests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "flows", "code-change-v1.yaml"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string Shipped => Path.Combine(RepoRoot(), "flows");
    private static readonly string[] NewPrompts = ["write-tests-v2", "pass-tests-v2", "verify-v2", "diagnose-test-failure", "repair-tests"];

    // ---- shipped files ----

    [Fact]
    public void V4_LoadsWithPolicyRecoveryAndTheRequiredMainSteps()
    {
        var flow = FlowLoader.Load(Path.Combine(Shipped, "code-change-v4.yaml"));
        Assert.Equal("code-change-v4", flow.Name);
        Assert.Equal(["MoveToWorktree", "/write-tests-v2", "CheckCommand", "Commit", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit", "MergeToMain", "Push", "CleanUpWorktree"],
            flow.Steps.Select(s => s.Action).Where(a => a != "AwaitApproval"));
        var names = flow.Steps.Select(s => s.Action).ToList();
        if (names.Contains("AwaitApproval"))
            Assert.Equal(names.LastIndexOf("Commit") + 1, names.IndexOf("AwaitApproval"));
        Assert.NotNull(flow.Policy);
        Assert.True(File.Exists(flow.Policy));
        Assert.NotEmpty(flow.Recovery!);
        var recovery = flow.Recovery!.Values.SelectMany(r => r.Steps).Select(s => s.Action).ToList();
        Assert.Contains("/diagnose-test-failure", recovery);
        Assert.Contains("/repair-tests", recovery);
        Assert.Contains("CheckRed", recovery);
    }

    [Fact]
    public void NewPromptsExist_NextToTheOriginals_AndOriginalsStay()
    {
        foreach (var n in NewPrompts)
            Assert.StartsWith($"# /{n}", File.ReadAllText(Path.Combine(Shipped, "actions", n + ".md")));
        foreach (var n in new[] { "write-tests", "pass-tests", "verify" })
            Assert.True(File.Exists(Path.Combine(Shipped, "actions", n + ".md")), n);
        Assert.Equal(["MoveToWorktree", "/write-tests", "/pass-tests", "CheckTests", "/verify", "Commit", "MergeToMain", "Push", "CleanUpWorktree"],
            FlowLoader.Load(Path.Combine(Shipped, "code-change-v3.yaml")).Steps.Select(s => s.Action));
    }

    private static string Prompt(string n) => File.ReadAllText(Path.Combine(Shipped, "actions", n + ".md"));

    [Fact]
    public void PassTestsV2_ReportsSuspectedTestDefect_InsteadOfEditingTests() =>
        Assert.Contains("suspected_test_defect", Prompt("pass-tests-v2"));

    [Fact]
    public void VerifyV2_CanReportTestDefect_EvenWhenGreen()
    {
        Assert.Contains("test_defect", Prompt("verify-v2"));
        Assert.Contains("green", Prompt("verify-v2"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Diagnose_IsReadOnly_AndNamesItsVerdicts()
    {
        var p = Prompt("diagnose-test-failure");
        Assert.Contains("read-only", p, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("test_defect", p);
        Assert.Contains("implementation_defect", p);
    }

    // ---- CheckRed in the loader ----

    [Fact]
    public void FlowLoader_AcceptsCheckRed_InARecoveryPath()
    {
        using var env = new TestEnv();
        File.WriteAllText(Path.Combine(env.FlowDir, "policy.json"), "[]");
        env.WriteFlow("name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n    id: a\nrecovery:\n  p:\n    max_attempts: 1\n    steps:\n      - action: CheckRed\n        command: echo hi\n    return_to: a\n");
        Assert.Contains(FlowLoader.Load(env.FlowFile).Recovery!["p"].Steps, s => s.Action == "CheckRed");
    }

    [Fact]
    public void FlowLoader_CheckRedRequiresACommand()
    {
        using var env = new TestEnv();
        env.WriteFlow("name: x\nsteps:\n  - action: CheckRed\n");
        Assert.Throws<InvalidFlowException>(() => FlowLoader.Load(env.FlowFile));
    }

    [Fact]
    public void FlowLoader_CheckRedRequiresAFullCommitIdWhenBaseIsExplicit()
    {
        using var env = new TestEnv();
        env.WriteFlow("name: x\nsteps:\n  - action: CheckRed\n    command: echo hi\n    base_commit: main\n");
        Assert.Contains("base_commit must be a full Git commit ID",
            Assert.Throws<InvalidFlowException>(() => FlowLoader.Load(env.FlowFile)).Message);
    }

    [Fact]
    public async Task CheckRed_UsesExplicitBaseAndOverlaysRepairedTests()
    {
        using var g = new GitEnv();
        using var env = new TestEnv();
        g.Write("implementation.txt", "defective");
        GitEnv.Git(g.Ws, "add", "implementation.txt");
        GitEnv.Git(g.Ws, "commit", "-qm", "Defective implementation");
        var baseline = g.Head();
        g.Write("implementation.txt", "fixed");
        GitEnv.Git(g.Ws, "add", "implementation.txt");
        GitEnv.Git(g.Ws, "commit", "-qm", "Fixed implementation");
        var candidate = g.Head();
        g.Write("tests/repaired.txt", "repaired");

        var script = env.Script("red.sh", """
            test "$(cat implementation.txt)" = defective || exit 2
            test "$(cat tests/repaired.txt)" = repaired || exit 3
            printf '%s' '<TestRun><Results><UnitTestResult testName="Fixture.Case" outcome="Failed"><Output><ErrorInfo><Message>expected defect</Message></ErrorInfo></Output></UnitTestResult></Results></TestRun>' > "$SMALL_GRAPH_CHECK_RED_RESULTS/check.trx"
            exit 1
            """);
        env.WriteFlow($"""
            name: explicit-red-baseline
            steps:
              - action: CheckRed
                command: sh "{script}"
                base_commit: '{baseline}'
                test_name: Fixture.Case
                expected_failure: expected defect
            """);

        var (code, output, error) = await env.RunAsync(
            ["run", "--flow", env.FlowFile, "--intent", env.Intent, "--workspace", g.Ws, "--runs-dir", env.RunsDir]);

        Assert.True(code == 0, output + error);
        Assert.Contains($"base commit {baseline}", output);
        Assert.Equal(candidate, g.Head());
        Assert.Equal("repaired", File.ReadAllText(Path.Combine(g.Ws, "tests", "repaired.txt")));
        Assert.Single(GitEnv.Git(g.Ws, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    // ---- scripted end-to-end ----

    private sealed class Scn : IDisposable
    {
        public GitRunEnv G { get; } = new();
        public string Before { get; private set; } = "";
        public int Code; public string Out = "", Err = "";
        public string Text => Out + Err;
        public TestEnv Env => G.Env;
        public void Dispose() => G.Dispose();

        public List<string> Actions => Env.Jobs().Select(j => (string)j["action"]).ToList();
        public string Status => (string)Env.RunYaml()["status"];
        public int Count(string action) => Actions.Count(a => a == action);
        public int Loops()
        {
            var o = new StringWriter();
            Cli.RunAsync(["loops", "list", "--runs-dir", Env.RunsDir], o, new StringWriter(), CancellationToken.None).GetAwaiter().GetResult();
            return o.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        }
        public int WorktreeCount => GitEnv.Git(G.Ws, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        public string RemoteMain => GitEnv.Git(G.Remote, "rev-parse", "main").Trim();

        /// <param name="calls">Per agentic Action, one shell snippet per call (the last repeats). A snippet ends by calling <c>emit</c>.</param>
        /// <param name="buildFailures">When set, the `dotnet build` gates run a script that fails this many times in total, then passes.</param>
        public async Task RunAsync(Dictionary<string, string[]> calls, string? redResults = null, int? buildFailures = null)
        {
            var g = G; var env = Env;
            Directory.CreateDirectory(Path.Combine(g.Ws, "tests"));
            File.WriteAllText(Path.Combine(g.Ws, "tests", "base.txt"), "GOOD baseline\n");
            GitEnv.Git(g.Ws, "add", "-A"); GitEnv.Git(g.Ws, "commit", "-q", "-m", "baseline test"); GitEnv.Git(g.Ws, "push", "-q", "origin", "main");
            Before = g.Head();

            foreach (var f in Directory.GetFiles(Path.Combine(Shipped, "actions")))
                File.Copy(f, Path.Combine(env.FlowDir, "actions", Path.GetFileName(f)), overwrite: true);
            var flow = FlowLoader.Load(Path.Combine(Shipped, "code-change-v4.yaml"));
            var rel = Path.GetRelativePath(Shipped, flow.Policy!);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(env.FlowDir, rel))!);
            File.Copy(flow.Policy!, Path.Combine(env.FlowDir, rel), overwrite: true);

            var reportOverride = Path.Combine(env.Root, "red-results.trx");
            if (redResults is not null) File.WriteAllText(reportOverride, redResults);
            env.Script("check.sh", $$"""
                fail() {
                    if [ -n "${SMALL_GRAPH_CHECK_RED_RESULTS:-}" ]; then
                        report="$SMALL_GRAPH_CHECK_RED_RESULTS/check-red.trx"
                        if [ -f '{{reportOverride}}' ]; then
                            cp '{{reportOverride}}' "$report"
                        else
                            printf '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results><UnitTestResult testName="Fixture.ExpectedTest" outcome="Failed"><Output><ErrorInfo><Message>%s</Message></ErrorInfo></Output></UnitTestResult></Results></TestRun>' "$1" > "$report"
                        fi
                    fi
                    echo "$1"
                    exit 1
                }
                case "$(cat tests/t.txt 2>/dev/null)" in *GOOD*) ;; *) fail BAD_TEST;; esac
                case "$(cat tests/fixtures/f.txt 2>/dev/null)" in *BAD*) fail BAD_TEST;; esac
                [ -f src/impl.txt ] || fail MISSING_IMPL
                mkdir -p cov/a && printf '<coverage line-rate="0.95" />' > cov/a/coverage.cobertura.xml
                """);
            var yaml = File.ReadAllText(Path.Combine(Shipped, "code-change-v4.yaml"));
            // the tests-compile gate (`dotnet build`) must pass; every other command (CheckTests, CheckRed) runs the scripted check
            yaml = System.Text.RegularExpressions.Regex.Replace(yaml, @"^(\s*)command:\s*dotnet build\s*$", "$1command: true", System.Text.RegularExpressions.RegexOptions.Multiline);
            yaml = System.Text.RegularExpressions.Regex.Replace(yaml, @"^(\s*)command:(?!\s*true\s*$).*$", $"$1command: sh {Path.Combine(env.Root, "check.sh")}", System.Text.RegularExpressions.RegexOptions.Multiline);
            yaml = System.Text.RegularExpressions.Regex.Replace(yaml, @"^(\s*)coverage_dir:.*$", "$1coverage_dir: cov", System.Text.RegularExpressions.RegexOptions.Multiline);
            if (buildFailures is int bf)
            {
                env.Script("build.sh", $"f='{env.Root}/cnt-build'; c=$(cat \"$f\" 2>/dev/null || echo 0); c=$((c+1)); echo $c > \"$f\"; [ $c -gt {bf} ] || {{ echo 'error CS0001: does not compile'; exit 1; }}\n");
                yaml = yaml.Replace("command: true", $"command: sh {Path.Combine(env.Root, "build.sh")}");
            }
            env.WriteFlow(yaml);

            var sb = new System.Text.StringBuilder();
            sb.Append($"ROOT='{env.Root}'\n");
            sb.Append("emit() { printf '{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"structured_output\":{\"outcome\":\"%s\",\"summary\":\"%s\",\"reason\":\"%s\"%s}}' \"$1\" \"$2\" \"$3\" \"${4:-}\"; }\n");
            sb.Append("cnt() { f=\"$ROOT/cnt-$1\"; c=$(cat \"$f\" 2>/dev/null || echo 0); c=$((c+1)); echo $c > \"$f\"; echo $c; }\n");
            sb.Append("mkdir -p tests/fixtures src\ncase \"$2\" in\n");
            foreach (var (action, list) in calls)
            {
                sb.Append($"\"# /{action}\"*) n=$(cnt {action}); case $n in\n");
                for (var i = 0; i < list.Length; i++) sb.Append($"{(i == list.Length - 1 ? "*" : (i + 1).ToString())}) {list[i]};;\n");
                sb.Append("esac;;\n");
            }
            sb.Append("*) emit pass done '';;\nesac\n");
            env.Harness = env.Script("scripted.sh", sb.ToString());
            (Code, Out, Err) = await env.RunAsync();
        }

        public async Task<(int, string)> ApproveAsync()
        {
            var (c, o, e) = await Env.RunAsync(["approve", G.RunId, "--runs-dir", Env.RunsDir, "--harness", Env.Harness]);
            return (c, o + e);
        }
    }

    private const string Impl = "echo impl > src/impl.txt";
    private static string Emit(string outcome, string summary, string reason = "") => $"emit {outcome} '{summary}' '{reason}'";
    private static string WriteTests(string text = "GOOD v1", string fixture = "OK") =>
        $"printf '%s\\n' '{text}' > tests/t.txt; printf '%s\\n' '{fixture}' > tests/fixtures/f.txt; {Emit("pass", "wrote tests")}";
    private static string Repair(string text = "GOOD v2", string path = "tests/t.txt") => $"printf '%s\\n' '{text}' > {path}; {Emit("pass", "repaired the test")}";
    private static string Diagnose(string reason = "test_defect", string outcome = "pass")
    {
        var verdict = Emit(outcome, "REPRO-MARKER diagnosis", reason);
        return reason == "test_defect" && outcome == "pass"
            ? verdict + """ ',"red_check":{"test_name":"Fixture.ExpectedTest","expected_failure":"MISSING_IMPL"}'"""
            : verdict;
    }
    private static readonly string Pass = Emit("pass", "ok");

    private static Dictionary<string, string[]> Calls(string wt, string[] pt, string[]? verify = null, string[]? diag = null, string[]? repair = null) => new()
    {
        ["write-tests-v2"] = [wt],
        ["pass-tests-v2"] = pt,
        ["verify-v2"] = verify ?? [Pass],
        ["diagnose-test-failure"] = diag ?? [Diagnose()],
        ["repair-tests"] = repair ?? [Repair()],
    };

    private static readonly string[] Start = ["MoveToWorktree", "/write-tests-v2", "CheckCommand", "Commit", "/pass-tests-v2"];
    private static readonly string[] Recover = ["/diagnose-test-failure", "/repair-tests", "CheckRed", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"];

    // tests that do not compile: one rewrite, then the build check again

    [Fact]
    public async Task TestsDoNotCompile_RewrittenOnce_ThenContinuesAndWaitsForApproval()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {Pass}"]), buildFailures: 1);

        Assert.True(s.Code == 0, s.Text);
        Assert.Equal(["MoveToWorktree", "/write-tests-v2", "CheckCommand", "/write-tests-v2", "CheckCommand", "Commit", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"], s.Actions);
        Assert.Equal(["rewrite-tests#1"], Routes(s));
        Assert.Equal("awaiting_approval", s.Status);
        Assert.Equal(s.Before, s.RemoteMain);

        var trigger = s.Env.Jobs().First(j => (string)j["action"] == "CheckCommand");
        var retry = s.Env.Jobs().Last(j => (string)j["action"] == "/write-tests-v2");
        var prompt = File.ReadAllText(Path.Combine(s.Env.RunDir, (string)retry["evidence"], "prompt.md"));
        Assert.Contains((string)trigger["evidence"], prompt);
    }

    [Fact]
    public async Task TestsDoNotCompile_AfterTheRewrite_EndsFailed()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {Pass}"]), buildFailures: 2);

        Assert.Equal(1, s.Code);
        Assert.Equal(["MoveToWorktree", "/write-tests-v2", "CheckCommand", "/write-tests-v2", "CheckCommand"], s.Actions);
        Assert.DoesNotContain("/pass-tests-v2", s.Actions);
        Assert.DoesNotContain("Commit", s.Actions);
        Assert.Equal(1, s.Loops());
    }

    // 1. normal pass publishes automatically

    [Fact]
    public async Task NormalPass_PublishesWithoutApproval()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {Pass}"]));

        Assert.True(s.Code == 0, s.Text);
        Assert.Equal("completed", s.Status);
        Assert.Equal([.. Start, "CheckTests", "/verify-v2", "Commit", "MergeToMain", "Push", "CleanUpWorktree"], s.Actions);
        Assert.DoesNotContain("run.awaiting_approval", s.Env.Events());
        Assert.Equal(s.G.Head(), s.RemoteMain);
        Assert.NotEqual(s.Before, s.RemoteMain);
        Assert.False(Directory.Exists(s.G.Worktree));
        var titles = GitEnv.Git(s.G.Ws, "log", "--format=%s", $"{s.Before}..main").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(titles, t => t.EndsWith(" (red-tests)"));   // the red commit came in with the run branch (now merged to main)
    }

    // 2/3/4. a defective test or fixture is diagnosed, repaired, re-verified, and waits for approval

    public static TheoryData<string, string, string[], string, string, string> Repairs => new()
    {
        // trigger: /pass-tests-v2 suspects the test
        { "FINDING-MARKER", "tests/t.txt", [.. Start, "/diagnose-test-failure", "/repair-tests", "CheckRed", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"],
          "BAD v1", "OK", "pt" },
        // trigger: CheckTests fails on a defective fixture
        { "tests failed", "tests/fixtures/f.txt", [.. Start, "CheckTests", "/diagnose-test-failure", "/repair-tests", "CheckRed", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"],
          "GOOD v1", "BAD fixture", "ct" },
        // trigger: /verify-v2 reports a test defect on a green suite
        { "FINDING-MARKER", "tests/t.txt", [.. Start, "CheckTests", "/verify-v2", "/diagnose-test-failure", "/repair-tests", "CheckRed", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"],
          "GOOD weak", "OK", "vf" },
    };

    [Theory]
    [MemberData(nameof(Repairs))]
    public async Task DefectiveTest_IsRepaired_ThenWaitsForApproval_ThenPublishes(string finding, string repaired, string[] expectedActions, string text, string fixture, string kind)
    {
        using var s = new Scn();
        var pt = kind == "pt" ? new[] { $"{Impl}; {Emit("fail", "FINDING-MARKER bad test", "suspected_test_defect")}", Pass } : [$"{Impl}; {Pass}"];
        var vf = kind == "vf" ? new[] { Emit("fail", "FINDING-MARKER weak test", "test_defect"), Pass } : [Pass];
        var repair = repaired.EndsWith("f.txt") ? Repair("OK", repaired) : Repair("GOOD v2", repaired);
        await s.RunAsync(Calls(WriteTests(text, fixture), pt, vf, repair: [repair]));
        var g = s.G;

        Assert.True(s.Code == 0, s.Text);
        Assert.Equal(expectedActions, s.Actions);
        Assert.Equal("awaiting_approval", s.Status);
        Assert.Equal(s.Before, g.Head("main"));
        Assert.Equal(s.Before, s.RemoteMain);
        Assert.True(Directory.Exists(g.Worktree));
        Assert.Equal(2, s.WorktreeCount);                                          // the CheckRed workspace is gone
        Assert.True(File.Exists(Path.Combine(g.Worktree, "src", "impl.txt")));      // base check did not touch the candidate
        Assert.Equal("", GitEnv.Git(g.Worktree, "status", "--porcelain").Trim());

        // what the reviewer sees
        Assert.Contains(g.Head(g.RunId), s.Text);   // exact candidate commit
        Assert.Contains(finding, s.Text);           // original finding
        Assert.Contains("REPRO-MARKER", s.Text);    // reproduction / diagnosis
        Assert.Contains(repaired, s.Text);          // repair diff
        Assert.Contains("line coverage", s.Text);   // final check results

        var (code, text2) = await s.ApproveAsync();
        Assert.True(code == 0, text2);
        Assert.Equal("completed", s.Status);
        Assert.Equal(g.Head(), s.RemoteMain);
        Assert.NotEqual(s.Before, s.RemoteMain);
        Assert.False(Directory.Exists(g.Worktree));
        Assert.Contains(repaired.EndsWith("f.txt") ? "OK" : "GOOD v2", GitEnv.Git(g.Ws, "show", $"main:{repaired}"));
    }

    [Fact]
    public async Task Diagnose_ReceivesTheTriggeringJobsEvidence()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("GOOD v1", "BAD fixture"), [$"{Impl}; {Pass}"], repair: [Repair("OK", "tests/fixtures/f.txt")]));

        var trigger = s.Env.Jobs().First(j => (string)j["action"] == "CheckTests");
        var diag = s.Env.Jobs().First(j => (string)j["action"] == "/diagnose-test-failure");
        var prompt = File.ReadAllText(Path.Combine(s.Env.RunDir, (string)diag["evidence"], "prompt.md"));
        Assert.Contains((string)trigger["evidence"], prompt);
        Assert.Contains("intent.md", prompt);
    }

    // 2. unresolved findings stop with an Open Loop and keep the worktree

    [Theory]
    [InlineData("fail", "ambiguous_intent")]
    [InlineData("fail", "inconclusive")]
    [InlineData("pass", "inconclusive")]
    [InlineData("pass", "baseline_test_defect")]
    public async Task UnresolvedDiagnosis_OpensLoop_AndPreservesWorktree(string outcome, string reason)
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}"], diag: [Diagnose(reason, outcome)]));

        Assert.Equal(1, s.Code);
        Assert.Equal([.. Start, "/diagnose-test-failure"], s.Actions);
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.True(s.G.BranchExists(s.G.RunId));
        Assert.Equal("BAD v1", File.ReadAllText(Path.Combine(s.G.Worktree, "tests", "t.txt")).Trim());
        Assert.Equal(s.Before, s.RemoteMain);
        Assert.DoesNotContain("run.awaiting_approval", s.Env.Events());
    }

    [Fact]
    public async Task Diagnose_ThatModifiesTheWorkspace_DoesNotProceedToRepair()
    {
        using var s = new Scn();
        var diag = $"printf 'GOOD sneaky\\n' > tests/t.txt; {Diagnose()}";
        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}"], diag: [diag]));

        Assert.NotEqual(0, s.Code);
        Assert.DoesNotContain("/repair-tests", s.Actions);
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
    }

    [Fact]
    public async Task WriteTestsV2Failure_StillStopsWithEvidence_EvenForARoutableReason()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(Emit("fail", "cannot write tests", "test_defect"), [Pass]));

        Assert.Equal(1, s.Code);
        Assert.Equal(["MoveToWorktree", "/write-tests-v2"], s.Actions);
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
    }

    // 2. implementation defects: one scoped retry of /pass-tests-v2

    [Fact]
    public async Task ImplementationDefect_ReturnsToPassTestsOnce_WithoutRepairingTests()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests(), [Pass, $"{Impl}; {Pass}"], diag: [Diagnose("implementation_defect")]));

        Assert.Equal([.. Start, "CheckTests", "/diagnose-test-failure", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"], s.Actions.TakeWhile(a => a != "MergeToMain"));
        Assert.DoesNotContain("/repair-tests", s.Actions);
        Assert.DoesNotContain("CheckRed", s.Actions);
        Assert.True(s.Code == 0, s.Text);
    }

    [Fact]
    public async Task ImplementationDefect_RetryIsLimitedToOne()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests(), [Pass], diag: [Diagnose("implementation_defect")]));

        Assert.Equal(1, s.Code);
        Assert.Equal(2, s.Count("/pass-tests-v2"));
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
    }

    // verifier-found implementation defects: direct, single retry of /pass-tests-v2 (no diagnosis)

    private static readonly string[] DirectRetry = [.. Start, "CheckTests", "/verify-v2", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"];

    [Fact]
    public void VerifyV2_ReportsImplementationDefect_NamingRequirementDiscrepancyAndEvidence()
    {
        var p = Prompt("verify-v2");
        Assert.Contains("implementation_defect", p);
        Assert.Contains("requirement", p, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("discrepancy", p, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VerifierImplementationDefect_OnGreenSuite_RetriesOnce_ReverifiesAndWaitsForApproval()
    {
        using var s = new Scn();
        var vf = new[] { Emit("fail", "VERIFIER-FINDING-MARKER requirement X missed", "implementation_defect"), Pass };
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {Pass}"], vf));

        Assert.True(s.Code == 0, s.Text);
        Assert.Equal(DirectRetry, s.Actions);
        Assert.DoesNotContain("/diagnose-test-failure", s.Actions);
        Assert.DoesNotContain("/repair-tests", s.Actions);
        Assert.DoesNotContain("CheckRed", s.Actions);
        Assert.Equal("awaiting_approval", s.Status);
        Assert.Equal(s.Before, s.RemoteMain);                        // merge and push stay behind the gate
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.Equal("GOOD v1", File.ReadAllText(Path.Combine(s.G.Worktree, "tests", "t.txt")).Trim());   // tests preserved
        Assert.Contains("VERIFIER-FINDING-MARKER", s.Text);          // reviewer sees the original finding

        var (code, text) = await s.ApproveAsync();
        Assert.True(code == 0, text);
        Assert.Equal("completed", s.Status);
        Assert.Equal(s.G.Head(), s.RemoteMain);
    }

    [Fact]
    public async Task VerifierImplementationDefect_RetryReceivesTheVerifiersEvidence()
    {
        using var s = new Scn();
        var vf = new[] { Emit("fail", "VERIFIER-FINDING-MARKER", "implementation_defect"), Pass };
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {Pass}"], vf));

        var trigger = s.Env.Jobs().First(j => (string)j["action"] == "/verify-v2");
        var retry = s.Env.Jobs().Where(j => (string)j["action"] == "/pass-tests-v2").Last();
        var prompt = File.ReadAllText(Path.Combine(s.Env.RunDir, (string)retry["evidence"], "prompt.md"));
        Assert.Contains((string)trigger["evidence"], prompt);
        Assert.Contains("intent.md", prompt);
    }

    [Fact]
    public async Task VerifierImplementationDefect_RepeatedAfterRetry_RunsNoSecondRetry_AndOpensLoop()
    {
        using var s = new Scn();
        var vf = Emit("fail", "VERIFIER-FINDING-MARKER still missed", "implementation_defect");
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {Pass}"], [vf]));

        Assert.Equal(1, s.Code);
        Assert.Equal([.. Start, "CheckTests", "/verify-v2", "/pass-tests-v2", "CheckTests", "/verify-v2"], s.Actions);
        Assert.Equal(2, s.Count("/pass-tests-v2"));
        Assert.Equal(1, s.Count("Commit"));   // only the red-tests commit; no final Commit
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.True(s.G.BranchExists(s.G.RunId));
        Assert.Equal(s.Before, s.RemoteMain);
        Assert.DoesNotContain("run.awaiting_approval", s.Env.Events());
    }

    [Fact]
    public async Task VerifierImplementationDefect_SharesTheRetryBudgetWithDiagnosis()
    {
        using var s = new Scn();
        // first the suite is red-looking via /pass-tests-v2 diagnosis -> implementation retry, then the verifier also finds a defect
        var pt = new[] { Emit("fail", "FINDING-MARKER", "suspected_test_defect"), Pass };
        var vf = Emit("fail", "VERIFIER-FINDING-MARKER", "implementation_defect");
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {pt[0]}", $"{Impl}; {pt[1]}"], [vf], diag: [Diagnose("implementation_defect")]));

        Assert.Equal(1, s.Code);
        Assert.Equal(2, s.Count("/pass-tests-v2"));   // the one retry was spent by diagnosis
        Assert.Equal(1, s.Loops());
        Assert.Equal(1, s.Count("Commit"));   // only the red-tests commit; no final Commit
    }

    [Theory]
    [InlineData("ambiguous_intent")]
    [InlineData("inconclusive")]
    [InlineData("")]
    public async Task VerifierFailure_AmbiguousOrInconclusive_DoesNotTriggerRepair_AndOpensLoop(string reason)
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {Pass}"], [Emit("fail", "VERIFIER-FINDING-MARKER", reason)]));

        Assert.Equal(1, s.Code);
        Assert.Equal([.. Start, "CheckTests", "/verify-v2"], s.Actions);
        Assert.Equal(1, s.Count("/pass-tests-v2"));
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.Equal(s.Before, s.RemoteMain);
    }

    // 3. bounded, scoped repair

    [Theory]
    [InlineData("echo hacked > src/impl.txt")]       // implementation file
    [InlineData("echo weakened > tests/base.txt")]   // baseline test the Run did not change
    public async Task Repair_OutsideTheIdentifiedScope_IsRejected(string extra)
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}"], repair: [$"{extra}; {Repair()}"]));

        Assert.NotEqual(0, s.Code);
        Assert.Equal([.. Start, "/diagnose-test-failure", "/repair-tests"], s.Actions);
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.Equal(s.Before, s.RemoteMain);
        Assert.DoesNotContain("run.awaiting_approval", s.Env.Events());
    }

    [Fact]
    public async Task RepairThatIsStillRedForTheWrongReason_FailsCheckRed_AndStops()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}"], repair: [Repair("STILL BAD")]));

        Assert.Equal(1, s.Code);
        Assert.Equal([.. Start, "/diagnose-test-failure", "/repair-tests", "CheckRed"], s.Actions);
        Assert.Equal("fail", (string)s.Env.Jobs().Last()["outcome"]);
        Assert.Equal(1, s.Loops());
        Assert.Equal(2, s.WorktreeCount);
        Assert.True(Directory.Exists(s.G.Worktree));
    }

    [Fact]
    public async Task UnrelatedFailureCannotMakeCheckRedPassWhenTheDiagnosedTestPasses()
    {
        using var s = new Scn();
        const string report = """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="Fixture.ExpectedTest" outcome="Passed" />
                <UnitTestResult testName="Fixture.OtherTest" outcome="Failed">
                  <Output><ErrorInfo><Message>MISSING_IMPL</Message></ErrorInfo></Output>
                </UnitTestResult>
              </Results>
            </TestRun>
            """;

        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "bad test", "suspected_test_defect")}"]), redResults: report);

        Assert.Equal(1, s.Code);
        Assert.Equal([.. Start, "/diagnose-test-failure", "/repair-tests", "CheckRed"], s.Actions);
        Assert.Contains("'Fixture.ExpectedTest' did not fail against the base implementation", s.Text);
        Assert.Equal(1, s.Loops());
        Assert.Equal(s.Before, s.RemoteMain);
    }

    [Fact]
    public async Task RepairAttempt_IsLimitedToOnePerRun()
    {
        using var s = new Scn();
        var suspect = Emit("fail", "FINDING-MARKER again", "suspected_test_defect");
        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}", suspect]));

        Assert.Equal(1, s.Code);
        Assert.Equal(1, s.Count("/repair-tests"));
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.Equal(1, s.Count("Commit"));   // only the red-tests commit; no final Commit
    }
}
