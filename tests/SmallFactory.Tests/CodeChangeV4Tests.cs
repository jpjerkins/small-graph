using System.Text.Json;
using static SmallFactory.Tests.GitEnv;

namespace SmallFactory.Tests;

/// <summary>
/// The shipped <c>code-change-v4</c> Flow on the new engine: the real definitions and provider CLIs, a real Git
/// checkout with a bare remote, a scripted harness, and a scripted <c>dotnet</c> first on PATH.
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

    private static string V4 => Path.Combine(Shipped, "code-change-v4.yaml");

    private static readonly string[] Steps =
    [
        "MoveToWorktree", "WriteTests", "BuildTests", "Commit", "PassTests", "CheckTests", "Verify", "Commit",
        "ApproveIfRecovered", "MergeToMain", "Push", "CleanUpWorktree",
    ];

    private static List<FactoryStep> MainSteps() =>
        new FactoryFileLoader().Load(V4).Sequences["main"].Select(n => Assert.IsType<FactoryStep>(n)).ToList();

    private static string Prompt(string n) => File.ReadAllText(Path.Combine(Shipped, "actions", n + ".md"));

    [Fact]
    public void PassTestsV2_ReportsSuspectedTestDefect_InsteadOfEditingTests() =>
        Assert.Contains("suspected-test-defect", Prompt("pass-tests-v2"));

    [Fact]
    public void VerifyV2_CanReportTestDefect_EvenWhenGreen()
    {
        Assert.Contains("test-defect", Prompt("verify-v2"));
        Assert.Contains("green", Prompt("verify-v2"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Diagnose_IsReadOnly_AndNamesItsVerdicts()
    {
        var p = Prompt("diagnose-test-failure");
        Assert.Contains("read-only", p, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("test-defect", p);
        Assert.Contains("implementation-defect", p);
    }

    [Fact]
    public void VerifyV2_ReportsImplementationDefect_NamingRequirementDiscrepancyAndEvidence()
    {
        var p = Prompt("verify-v2");
        Assert.Contains("implementation-defect", p);
        Assert.Contains("requirement", p, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("discrepancy", p, StringComparison.OrdinalIgnoreCase);
    }

    // ---- definitions ----

    private static List<FactoryStep> AllSteps() =>
        new FactoryFileLoader().Load(V4).Sequences.Values.SelectMany(n => n).OfType<FactoryStep>().ToList();

    /// <summary>The first Step a handler's call runs.</summary>
    private static FactoryStep Called(FactoryFlow flow, FactoryStep step, string outcome)
    {
        var node = flow.Sequences[Assert.IsType<string>(step.Handlers[outcome].Call)][0];
        while (node is FactoryCall call) node = flow.Sequences[call.Sequence][0];
        return Assert.IsType<FactoryStep>(node);
    }

    [Fact]
    public void V4_IsAFactoryFlow_WithRecoverySequencesAndHandlers()
    {
        Assert.True(FactoryFileLoader.IsFactoryFlow(V4));

        var flow = new FactoryFileLoader().Load(V4);

        var steps = flow.Sequences["main"].Select(n => Assert.IsType<FactoryStep>(n)).ToList();
        Assert.Equal(Steps, steps.Select(s => s.Action.Name));
        Assert.Equal(
            [
                "BuildTests build-failed WriteTests", "CheckTests tests-failed DiagnoseTestFailure",
                "PassTests suspected-test-defect DiagnoseTestFailure", "Verify implementation-defect PassTests",
                "Verify test-defect DiagnoseTestFailure",
            ],
            steps.SelectMany(s => s.Handlers.Where(h => h.Value.Call is not null)
                .Select(h => $"{s.Action.Name} {h.Key} {Called(flow, s, h.Key).Action.Name}")).Order(StringComparer.Ordinal));
        var diagnose = AllSteps().First(s => s.Action.Name == "DiagnoseTestFailure");
        Assert.Equal("RepairTests", Called(flow, diagnose, "test-defect").Action.Name);
        Assert.Equal("PassTests", Called(flow, diagnose, "implementation-defect").Action.Name);
        Assert.Equal(["red-tests", ""], steps.Where(s => s.Action.Name == "Commit").Select(s => s.With["label"]));
        Assert.Matches(@"(?m)^on:\s*\{\s*\}", File.ReadAllText(Path.Combine(RepoRoot(), "factory.yaml")));
    }

    [Fact]
    public void V4_PinsTheDefinitionsScriptAndPrompts()
    {
        var files = new FactoryFileLoader().Load(V4).Files.Select(f => f.Replace('\\', '/')).ToList();

        string[] expected =
        [
            "factory.yaml", "flows/code-change-v4.yaml", .. Steps.Distinct().Select(a => $"actions/{a}.yaml"),
            "scripts/approve-if-recovered.sh", "flows/actions/write-tests-v2.md", "flows/actions/pass-tests-v2.md",
            "flows/actions/verify-v2.md",
            "actions/DiagnoseTestFailure.yaml", "actions/RepairTests.yaml", "actions/CheckRed.yaml",
            "flows/actions/diagnose-test-failure.md", "flows/actions/repair-tests.md",
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), files.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("MoveToWorktree", "small-graph-git move-to-worktree", true, "git-failed Fail Failed|moved Success Complete")]
    [InlineData("BuildTests", "dotnet build", false, "build-failed Fail Complete 1|passed Success Complete 0")]
    [InlineData("Commit", "small-graph-git commit", false, "committed Success Complete|git-failed Fail Failed|nothing-to-commit Fail Complete")]
    [InlineData("CheckTests", "small-graph-dotnet check-tests", false,
        "coverage-low Fail Complete|coverage-unknown Fail Complete|git-failed Fail Failed|passed Success Complete|tests-failed Fail Complete")]
    [InlineData("MergeToMain", "small-graph-git merge-to-main", true, "git-failed Fail Failed|merge-conflict Fail Complete|merged Success Complete")]
    [InlineData("Push", "small-graph-git push", false, "git-failed Fail Failed|pushed Success Complete")]
    [InlineData("CleanUpWorktree", "small-graph-git clean-up-worktree", false, "cleaned-up Success Complete|git-failed Fail Failed")]
    public void CommandActions_AreDeclared(string name, string command, bool changesFolder, string outcomes)
    {
        var action = MainSteps().First(s => s.Action.Name == name).Action;

        Assert.Equal(command, action.Command?.Trim());
        Assert.Equal(changesFolder, action.ChangesFolder);
        Assert.Null(action.MayChange);
        Assert.Equal(outcomes, Declared(action));
    }

    [Theory]
    [InlineData("WriteTests", "write-tests-v2", "fail Fail Complete|pass Success Complete")]
    [InlineData("PassTests", "pass-tests-v2", "fail Fail Complete|pass Success Complete|suspected-test-defect Fail Complete")]
    [InlineData("Verify", "verify-v2", "fail Fail Complete|implementation-defect Fail Complete|pass Success Complete|test-defect Fail Complete")]
    [InlineData("DiagnoseTestFailure", "diagnose-test-failure",
        "ambiguous-intent Fail Complete|baseline-test-defect Fail Complete|implementation-defect Success Complete|inconclusive Fail Complete|test-defect Success Complete")]
    [InlineData("RepairTests", "repair-tests", "blocked Undetermined Paused|fail Fail Complete|pass Success Complete")]
    public void PromptActions_AreDeclared_WithDescribedOutcomes(string name, string prompt, string outcomes)
    {
        var action = AllSteps().First(s => s.Action.Name == name).Action;

        Assert.Equal(Prompt(prompt), action.Prompt);
        Assert.False(action.ChangesFolder);
        Assert.Equal(outcomes, Declared(action));
        Assert.All(action.Outcomes, o => Assert.False(string.IsNullOrWhiteSpace(o.Description), o.Name));
        if (name == "RepairTests") Assert.Equal(["questions"], action.Outcomes.Single(o => o.Name == "blocked").Artifacts!);
        if (name is "Verify" or "DiagnoseTestFailure") Assert.Empty(Assert.IsAssignableFrom<IEnumerable<string>>(action.MayChange));
        else if (name != "RepairTests") Assert.Null(action.MayChange); // the Intent leaves RepairTests open
    }

    [Fact]
    public void CheckTests_HasTheV4Parameters()
    {
        var with = MainSteps().Single(s => s.Action.Name == "CheckTests").With;

        Assert.Equal(
            [
                "command=dotnet test --collect:\"XPlat Code Coverage\" --results-directory .small-graph-coverage",
                "coverage-dir=.small-graph-coverage", "min-line-rate=0.80",
            ],
            with.Select(p => $"{p.Key}={p.Value}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CheckRed_IsDeclared()
    {
        var step = AllSteps().First(s => s.Action.Name == "CheckRed");

        Assert.Equal("small-graph-dotnet check-red", step.Action.Command?.Trim());
        Assert.Equal("git-failed Fail Failed|red-confirmed Success Complete|red-not-confirmed Fail Complete", Declared(step.Action));
        Assert.Equal(
            "dotnet test --logger 'trx;LogFilePrefix=check-red' --results-directory \"$SMALL_GRAPH_CHECK_RED_RESULTS\"",
            step.With["command"]);
        Assert.Equal("", step.With["base-commit"]);
    }

    private static string Declared(ActionDefinition action) => string.Join('|', action.Outcomes
        .Select(o => $"{o.Name} {o.Result} {o.State} {o.ExitCode}".TrimEnd()).Order(StringComparer.Ordinal));

    // ---- end to end ----

    private sealed class V4Run : IDisposable
    {
        private readonly string? _path = Environment.GetEnvironmentVariable("PATH");
        public GitRunEnv G { get; } = new();
        public string Before { get; }
        public int Code;
        public string Text = "";

        public V4Run()
        {
            File.AppendAllText(Path.Combine(G.Ws, ".gitignore"), ".small-graph-coverage/\n");
            Git(G.Ws, "commit", "-qam", "ignore coverage");
            Git(G.Ws, "push", "-q", "origin", "main");
            Before = G.Head();
        }

        public string RunDir => G.Env.RunDir;
        public string Id => Path.GetFileName(RunDir);
        public string Worktree => Path.Combine(G.Ws, ".small-graph", "worktrees", Id);
        public string RemoteMain => Git(G.Remote, "rev-parse", "main").Trim();
        public string Log(string name) => Path.Combine(G.Env.Root, name);
        public string Status => (string)G.Env.RunYaml()["status"];

        public List<JsonElement> Ended => G.Env.Journal().Where(j => FactoryEnv.Event(j) == "attempt.ended").ToList();
        public List<string> Actions => Ended.Select(j => j.GetProperty("action").GetString()!).ToList();
        public string Last(string property) => Ended[^1].GetProperty(property).GetString()!;

        /// <summary>
        /// Scripts one Run. Each agent argument lists the outcomes of successive launches, comma separated; the last repeats.
        /// <paramref name="repaired"/> is what a repair writes: only REPAIRED fails against the red commit.
        /// </summary>
        public async Task RunAsync(string verify = "pass", string writeTests = "pass", string passTests = "pass",
            string verifyShell = "", int buildFailures = 0, int testFailures = 0, string lineRate = "0.95",
            string diagnose = "inconclusive", string repair = "pass", string repaired = "REPAIRED", string diagnoseShell = "",
            string passShell = "", Func<Task<(int, string, string)>>? launch = null)
        {
            var bin = Log("fakebin");
            Directory.CreateDirectory(bin);
            // `next <counter> <list>` sets v to the list's entry for this call.
            var next = $$"""
                next() {
                    n=$(($(cat '{{Log("n-")}}'$1 2>/dev/null || echo 0)+1)); echo $n > '{{Log("n-")}}'$1
                    v=$(echo "$2" | cut -d, -f$n); [ -n "$v" ] || v=${2##*,}
                }
                """;
            G.Env.Script(Path.Combine("fakebin", "dotnet"), next + "\n" + $$"""
                echo "$1 $(pwd -P)" >> '{{Log("dotnet.log")}}'
                [ -f tests/t.txt ] || exit 1
                case "$1" in
                build) next build x; [ $n -gt {{buildFailures}} ] || exit 1; exit 0 ;;
                test)
                    case "$*" in *LogFilePrefix=check-red*) red=1 ;; *) red= ;; esac
                    while [ $# -gt 0 ]; do [ "$1" = --results-directory ] && dir=$2; shift; done
                    if [ -n "$red" ]; then
                        result=Passed code=0
                        if grep -q REPAIRED tests/t.txt && [ ! -f src/impl.txt ]; then result=Failed code=1; fi
                        mkdir -p "$dir"
                        printf '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results><UnitTestResult testName="T.Repaired" outcome="%s"><Output><ErrorInfo><Message>EXPECTED-red-7f</Message></ErrorInfo></Output></UnitTestResult></Results></TestRun>' $result > "$dir/red.trx"
                        exit $code
                    fi
                    [ -f src/impl.txt ] || exit 1
                    next test x; [ $n -gt {{testFailures}} ] || exit 1
                    mkdir -p "$dir/a" && printf '<coverage line-rate="{{lineRate}}" />' > "$dir/a/coverage.cobertura.xml" ;;
                *) exit 64 ;;
                esac
                """);
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + _path);

            var pause = PauseEnv.Write(".small-graph/repair/.gitignore", "*")
                + PauseEnv.Write(".small-graph/repair/handoff.md", PauseEnv.HandoffText)
                + PauseEnv.Write(".small-graph/repair/questions.yaml", PauseEnv.Questions());
            G.Env.Harness = G.Env.Script("scripted.sh", next + "\n" + $$$"""
                emit() { printf '{"type":"result","subtype":"success","is_error":false,"structured_output":{"outcome":"%s","summary":"s"%s}}' "$1" "${2:-}"; }
                echo "$(pwd -P)" >> '{{{Log("harness.log")}}}'
                # a Flow that never stops recovering fails instead of hanging the test
                [ $(wc -l < '{{{Log("harness.log")}}}') -le 30 ] || exit 64
                case "$2" in
                "# /write-tests-v2"*) next write '{{{writeTests}}}'; mkdir -p tests; echo "GOOD $n" > tests/t.txt; emit $v ;;
                "# /pass-tests-v2"*) {{{(passShell.Length > 0 ? passShell : ":")}}}; next pass '{{{passTests}}}'; mkdir -p src; echo "impl $n" > src/impl.txt; emit $v ;;
                "# /verify-v2"*) {{{(verifyShell.Length > 0 ? verifyShell : ":")}}}; next verify '{{{verify}}}'; emit $v ;;
                "# /diagnose-test-failure"*)
                    {{{(diagnoseShell.Length > 0 ? diagnoseShell : ":")}}}; next diagnose '{{{diagnose}}}'
                    if [ $v = test-defect ]; then emit $v ',"test-name":"T.Repaired","expected-failure":"EXPECTED-red-7f"'; else emit $v; fi ;;
                "# /repair-tests"*)
                    next repair '{{{repair}}}'; printf '%s' "$2" > '{{{Log("repair-prompt.log")}}}'
                    if [ $v = blocked ]; then
                {{{pause}}}
                        emit blocked ',"artifacts":{"handoff":".small-graph/repair/handoff.md","questions":".small-graph/repair/questions.yaml"}'
                    else
                        [ $v != pass ] || echo {{{repaired}}} > tests/t.txt
                        emit $v
                    fi ;;
                *) exit 64 ;;
                esac
                """);
            G.Env.FlowFile = V4;
            var (code, output, err) = await (launch?.Invoke() ?? G.Env.RunAsync());
            (Code, Text) = (code, output + err);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("PATH", _path);
            G.Dispose();
        }
    }

    [Fact]
    public async Task HappyPath_PublishesAndCleansUp()
    {
        using var r = new V4Run();

        await r.RunAsync();

        Assert.True(r.Code == 0, r.Text);
        Assert.Equal("completed", r.Status);
        Assert.Equal(Steps, r.Actions);
        Assert.Equal(
            ["moved", "pass", "passed", "committed", "pass", "passed", "pass", "committed", "not-needed", "merged", "pushed", "cleaned-up"],
            r.Ended.Select(j => j.GetProperty("outcome").GetString()));

        // agent, build and tests all worked in the Run's worktree
        Assert.All(File.ReadAllLines(r.Log("harness.log")), dir => Assert.Equal(r.Worktree, dir));
        Assert.Equal([$"build {r.Worktree}", $"test {r.Worktree}"], File.ReadAllLines(r.Log("dotnet.log")));

        // the red commit holds the tests only; the implementation comes after it
        var commits = Git(r.G.Ws, "log", "--no-merges", "--reverse", "--format=%H %s", $"{r.Before}..main")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ', 2)).ToList();
        Assert.Equal(["Add prompt files (red-tests)", "Add prompt files"], commits.Select(c => c[1]));
        Assert.Equal("tests/t.txt", Git(r.G.Ws, "show", "--name-only", "--format=", commits[0][0]).Trim());
        Assert.Equal("src/impl.txt", Git(r.G.Ws, "show", "--name-only", "--format=", commits[1][0]).Trim());

        Assert.Equal(r.G.Head("main"), r.RemoteMain);
        Assert.NotEqual(r.Before, r.RemoteMain);
        Assert.False(Directory.Exists(r.Worktree));
        Assert.False(r.G.BranchExists(r.Id));
    }

    public static TheoryData<string, string, string> Halts => new()
    {
        { "write-tests", "WriteTests", "fail" },
        { "pass-tests", "PassTests", "fail" },
        { "coverage", "CheckTests", "coverage-low" },
        { "verify", "Verify", "fail" },
    };

    [Theory]
    [MemberData(nameof(Halts))]
    public async Task AFailingOutcome_HaltsBeforePublication(string what, string action, string outcome)
    {
        using var r = new V4Run();

        await r.RunAsync(
            writeTests: what == "write-tests" ? outcome : "pass",
            passTests: what == "pass-tests" ? outcome : "pass",
            lineRate: what == "coverage" ? "0.50" : "0.95",
            verify: what == "verify" ? outcome : "pass");

        Assert.True(r.Code == 1, r.Text);
        Assert.Equal(Steps.Take(Array.IndexOf(Steps, action) + 1), r.Actions);
        Assert.Equal(outcome, r.Last("outcome"));
        AssertAliveAndUnpublished(r);
    }

    [Fact]
    public async Task Verify_ThatChangesTheWorkspace_FailsTheAttempt()
    {
        using var r = new V4Run();

        await r.RunAsync(verifyShell: "echo meddled > src/impl.txt");

        Assert.True(r.Code == 2, r.Text);
        Assert.Equal(Steps.Take(Array.IndexOf(Steps, "Verify") + 1), r.Actions);
        Assert.Equal("failed", r.Last("state"));
        AssertAliveAndUnpublished(r);
    }

    private static void AssertAliveAndUnpublished(V4Run r)
    {
        Assert.Equal("halted", r.Status);
        Assert.Equal(r.Before, r.G.Head("main"));
        Assert.Equal(r.Before, r.RemoteMain);
        Assert.True(Directory.Exists(r.Worktree));
        Assert.True(r.G.BranchExists(r.Id));
    }
}
