using System.Text.Json;
using static SmallFactory.Tests.GitEnv;

namespace SmallFactory.Tests;

/// <summary>
/// The shipped <c>code-change-v4</c> Flow on the new engine: the real definitions and provider CLIs, a real Git
/// checkout with a bare remote, a scripted harness, and a scripted <c>dotnet</c> first on PATH.
/// </summary>
public partial class CodeChangeV4Tests
{
    private static string V4 => Path.Combine(Shipped, "code-change-v4.yaml");

    private static readonly string[] Steps =
    [
        "MoveToWorktree", "WriteTests", "BuildTests", "Commit", "PassTests", "CheckTests", "Verify", "Commit",
        "ApproveIfRecovered", "MergeToMain", "Push", "CleanUpWorktree",
    ];

    private static List<FactoryStep> MainSteps() =>
        new FactoryFileLoader().Load(V4).Sequences["main"].Select(n => Assert.IsType<FactoryStep>(n)).ToList();

    // ---- definitions ----

    [Fact]
    public void V4_IsAFactoryFlow_WithOneMainSequence_AndNoHandlers()
    {
        Assert.True(FactoryFileLoader.IsFactoryFlow(V4));

        var flow = new FactoryFileLoader().Load(V4);

        Assert.Equal(["main"], flow.Sequences.Keys);
        var steps = MainSteps();
        Assert.Equal(Steps, steps.Select(s => s.Action.Name));
        Assert.All(steps, s => Assert.Empty(s.Handlers));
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
    public void PromptActions_AreDeclared_WithDescribedOutcomes(string name, string prompt, string outcomes)
    {
        var action = MainSteps().Single(s => s.Action.Name == name).Action;

        Assert.Equal(Prompt(prompt), action.Prompt);
        Assert.False(action.ChangesFolder);
        Assert.Equal(outcomes, Declared(action));
        Assert.All(action.Outcomes, o => Assert.False(string.IsNullOrWhiteSpace(o.Description), o.Name));
        if (name == "Verify") Assert.Empty(Assert.IsAssignableFrom<IEnumerable<string>>(action.MayChange));
        else Assert.Null(action.MayChange);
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

        public async Task RunAsync(string verify = "pass", string writeTests = "pass", string passTests = "pass",
            string verifyShell = "", bool buildFails = false, bool testsFail = false, string lineRate = "0.95")
        {
            var bin = Log("fakebin");
            Directory.CreateDirectory(bin);
            G.Env.Script(Path.Combine("fakebin", "dotnet"), $$"""
                echo "$1 $(pwd -P)" >> '{{Log("dotnet.log")}}'
                [ -f tests/t.txt ] || exit 1
                case "$1" in
                build) exit {{(buildFails ? 1 : 0)}} ;;
                test)
                    [ -f src/impl.txt ] && [ {{(testsFail ? 1 : 0)}} = 0 ] || exit 1
                    while [ $# -gt 0 ]; do [ "$1" = --results-directory ] && dir=$2; shift; done
                    mkdir -p "$dir/a" && printf '<coverage line-rate="{{lineRate}}" />' > "$dir/a/coverage.cobertura.xml" ;;
                *) exit 64 ;;
                esac
                """);
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + _path);

            G.Env.Harness = G.Env.Script("scripted.sh", $$$"""
                emit() { printf '{"type":"result","subtype":"success","is_error":false,"structured_output":{"outcome":"%s","summary":"s"}}' "$1"; }
                echo "$(pwd -P)" >> '{{{Log("harness.log")}}}'
                case "$2" in
                "# /write-tests-v2"*) mkdir -p tests; echo GOOD > tests/t.txt; emit {{{writeTests}}} ;;
                "# /pass-tests-v2"*) mkdir -p src; echo impl > src/impl.txt; emit {{{passTests}}} ;;
                "# /verify-v2"*) {{{(verifyShell.Length > 0 ? verifyShell : ":")}}}; emit {{{verify}}} ;;
                *) exit 64 ;;
                esac
                """);
            G.Env.FlowFile = V4;
            var (code, output, err) = await G.Env.RunAsync();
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
        { "build", "BuildTests", "build-failed" },
        { "suspects-test", "PassTests", "suspected-test-defect" },
        { "pass-tests", "PassTests", "fail" },
        { "tests", "CheckTests", "tests-failed" },
        { "coverage", "CheckTests", "coverage-low" },
        { "verify", "Verify", "fail" },
        { "verify", "Verify", "test-defect" },
        { "verify", "Verify", "implementation-defect" },
    };

    [Theory]
    [MemberData(nameof(Halts))]
    public async Task AFailingOutcome_HaltsBeforePublication(string what, string action, string outcome)
    {
        using var r = new V4Run();

        await r.RunAsync(
            writeTests: what == "write-tests" ? outcome : "pass",
            buildFails: what == "build",
            passTests: what is "suspects-test" or "pass-tests" ? outcome : "pass",
            testsFail: what == "tests",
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
