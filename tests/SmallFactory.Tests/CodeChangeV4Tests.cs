namespace SmallFactory.Tests;

/// <summary>
/// The shipped <c>code-change-v4</c> Flow. Conventions these tests fix (the Intent leaves them open):
/// <list type="bullet">
/// <item>each new prompt file starts with the heading <c># /name</c>;</item>
/// <item>the policy shipped next to the Flow routes these (action, outcome, reason) triples: <c>/pass-tests-v2</c> fail <c>suspected_test_defect</c>,
/// <c>CheckTests</c> fail <c>test_command_failed</c>, <c>/verify-v2</c> fail <c>test_defect</c> to diagnosis; <c>/diagnose-test-failure</c> pass
/// <c>test_defect</c> to test repair and pass <c>implementation_defect</c> to one retry of <c>/pass-tests-v2</c>; anything else is unresolved;</item>
/// <item>tests and fixtures live under <c>tests/</c>; "changed by this Run" means added or modified there since the Run's base commit;</item>
/// <item><c>CheckRed</c> takes <c>command</c> and <c>expected_failure</c>: it runs <c>command</c> in a disposable workspace made from the base commit
/// with the Run-changed tests overlaid, and passes only if the command fails and its output contains <c>expected_failure</c>;</item>
/// <item>the optional pause is an <c>AwaitApproval</c> step in the main steps between <c>Commit</c> and <c>MergeToMain</c>, taken only after recovery changed the candidate.</item>
/// </list>
/// The scripted "project" is: tests/t.txt must contain GOOD, tests/fixtures/f.txt must not contain BAD, src/impl.txt must exist.
/// </summary>
public class CodeChangeV4Tests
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
        Assert.Equal(["MoveToWorktree", "/write-tests-v2", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit", "MergeToMain", "Push", "CleanUpWorktree"],
            flow.Steps.Select(s => s.Action).Where(a => a != "AwaitApproval"));
        var names = flow.Steps.Select(s => s.Action).ToList();
        if (names.Contains("AwaitApproval"))
            Assert.Equal(names.IndexOf("Commit") + 1, names.IndexOf("AwaitApproval"));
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
        env.WriteFlow("name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n    id: a\nrecovery:\n  p:\n    max_attempts: 1\n    steps:\n      - action: CheckRed\n        command: echo hi\n        expected_failure: boom\n    return_to: a\n");
        Assert.Contains(FlowLoader.Load(env.FlowFile).Recovery!["p"].Steps, s => s.Action == "CheckRed");
    }

    [Fact]
    public void FlowLoader_CheckRedRequiresACommand()
    {
        using var env = new TestEnv();
        env.WriteFlow("name: x\nsteps:\n  - action: CheckRed\n    expected_failure: boom\n");
        Assert.Throws<InvalidFlowException>(() => FlowLoader.Load(env.FlowFile));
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
        public async Task RunAsync(Dictionary<string, string[]> calls)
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

            env.Script("check.sh", """
                case "$(cat tests/t.txt 2>/dev/null)" in *GOOD*) ;; *) echo BAD_TEST; exit 1;; esac
                case "$(cat tests/fixtures/f.txt 2>/dev/null)" in *BAD*) echo BAD_TEST; exit 1;; esac
                [ -f src/impl.txt ] || { echo MISSING_IMPL; exit 1; }
                mkdir -p cov/a && printf '<coverage line-rate="0.95" />' > cov/a/coverage.cobertura.xml
                """);
            var yaml = File.ReadAllText(Path.Combine(Shipped, "code-change-v4.yaml"));
            yaml = System.Text.RegularExpressions.Regex.Replace(yaml, @"^(\s*)command:.*$", $"$1command: sh {Path.Combine(env.Root, "check.sh")}", System.Text.RegularExpressions.RegexOptions.Multiline);
            yaml = System.Text.RegularExpressions.Regex.Replace(yaml, @"^(\s*)coverage_dir:.*$", "$1coverage_dir: cov", System.Text.RegularExpressions.RegexOptions.Multiline);
            yaml = System.Text.RegularExpressions.Regex.Replace(yaml, @"^(\s*)expected_failure:.*$", "$1expected_failure: MISSING_IMPL", System.Text.RegularExpressions.RegexOptions.Multiline);
            env.WriteFlow(yaml);

            var sb = new System.Text.StringBuilder();
            sb.Append($"ROOT='{env.Root}'\n");
            sb.Append("emit() { printf '{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"structured_output\":{\"outcome\":\"%s\",\"summary\":\"%s\",\"reason\":\"%s\"}}' \"$1\" \"$2\" \"$3\"; }\n");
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
    private static string Diagnose(string reason = "test_defect", string outcome = "pass") => Emit(outcome, "REPRO-MARKER diagnosis", reason);
    private static readonly string Pass = Emit("pass", "ok");

    private static Dictionary<string, string[]> Calls(string wt, string[] pt, string[]? verify = null, string[]? diag = null, string[]? repair = null) => new()
    {
        ["write-tests-v2"] = [wt],
        ["pass-tests-v2"] = pt,
        ["verify-v2"] = verify ?? [Pass],
        ["diagnose-test-failure"] = diag ?? [Diagnose()],
        ["repair-tests"] = repair ?? [Repair()],
    };

    private static readonly string[] Start = ["MoveToWorktree", "/write-tests-v2", "/pass-tests-v2"];
    private static readonly string[] Recover = ["/diagnose-test-failure", "/repair-tests", "CheckRed", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"];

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
    public async Task RepairAttempt_IsLimitedToOnePerRun()
    {
        using var s = new Scn();
        var suspect = Emit("fail", "FINDING-MARKER again", "suspected_test_defect");
        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}", suspect]));

        Assert.Equal(1, s.Code);
        Assert.Equal(1, s.Count("/repair-tests"));
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.DoesNotContain("Commit", s.Actions);
    }
}
