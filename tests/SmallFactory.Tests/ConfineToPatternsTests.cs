namespace SmallFactory.Tests;

/// <summary>Test projects may live beside the code they test (<c>Providers/X/X.Tests/</c>), not only under <c>tests/</c>.</summary>
public partial class CodeChangeV4Tests
{
    private const string ProviderTest = "Providers/X/X.Tests/t.txt";
    private const string ProviderCode = "Providers/X/X/impl.txt";

    private static string WriteProviderFiles => $"mkdir -p Providers/X/X.Tests Providers/X/X; echo BAD > {ProviderTest}; echo stub > {ProviderCode}; {WriteTests("BAD v1")}";

    private static Task RunRepairAsync(Scn s, string repair) =>
        s.RunAsync(Calls(WriteProviderFiles, [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}", Pass], repair: [repair]));

    [Fact]
    public async Task Repair_MayFixATestProjectOutsideTheTestsFolder()
    {
        using var s = new Scn();
        await RunRepairAsync(s, $"echo GOOD > {ProviderTest}; {Repair()}");

        AssertAwaitingApproval(s);
        Assert.Contains("+GOOD", s.Out);
    }

    [Fact]
    public async Task Repair_MayNotEditCodeBesideATestProject()
    {
        using var s = new Scn();
        await RunRepairAsync(s, $"echo hacked > {ProviderCode}; {Repair()}");

        Assert.Equal(2, s.Code);
        Assert.Contains($"changed files outside its scope: {ProviderCode}", s.Text);
    }

    [Fact]
    public async Task CheckRed_OverlaysTestProjectsOutsideTheTestsFolder_ButNotTheirCode()
    {
        using var g = new GitEnv();
        using var env = new TestEnv();
        g.Write(ProviderTest, "defective");
        g.Write(ProviderCode, "base");
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-qm", "Defective test");
        g.Write(ProviderTest, "repaired");
        g.Write("Providers/X/X.Tests/New.txt", "new");
        g.Write(ProviderCode, "changed");
        var script = env.Script("red.sh", $"""
            test "$(cat {ProviderTest})" = repaired || exit 2
            test "$(cat Providers/X/X.Tests/New.txt)" = new || exit 3
            test "$(cat {ProviderCode})" = base || exit 4
            printf '%s' '<TestRun><Results><UnitTestResult testName="Fixture.Case" outcome="Failed"><Output><ErrorInfo><Message>expected defect</Message></ErrorInfo></Output></UnitTestResult></Results></TestRun>' > "$SMALL_GRAPH_CHECK_RED_RESULTS/check.trx"
            exit 1
            """);
        env.WriteFlow($"name: x\nsteps:\n  - action: CheckRed\n    command: sh \"{script}\"\n    test_name: Fixture.Case\n    expected_failure: expected defect\n");

        var (code, stdout, stderr) = await env.RunAsync(["run", "--flow", env.FlowFile, "--intent", env.Intent, "--workspace", g.Ws, "--runs-dir", env.RunsDir, "--harness", env.Harness]);

        Assert.True(code == 0, stdout + stderr);
    }

    private static Step LoadConfined(string confineTo)
    {
        using var env = new TestEnv();
        env.WriteFlow($"name: x\nsteps:\n  - action: /write-tests\n    confine_to: {confineTo}\n");
        return Assert.Single(FlowLoader.Load(env.FlowFile).Steps);
    }

    [Theory]
    [InlineData("tests", "tests/a.cs", true)]
    [InlineData("tests/", "tests/sub/a.cs", true)]
    [InlineData("tests", "tests2/a.cs", false)]
    [InlineData("[tests/, '*.Tests/*']", "tests/a.cs", true)]
    [InlineData("[tests/, '*.Tests/*']", "P/X.Tests/sub/a.cs", true)]
    [InlineData("[tests/, '*.Tests/*']", "P/X/a.cs", false)]
    [InlineData("[tests/, '*.Tests/*']", "P/X.Testsuite/a.cs", false)]
    public void ConfineTo_AcceptsAFolderOrAListOfFoldersAndPatterns(string confineTo, string file, bool allowed) =>
        Assert.Equal(allowed, LoadConfined(confineTo).MayChange(file));

    [Theory]
    [InlineData("''")]
    [InlineData("[]")]
    [InlineData("[tests, '']")]
    [InlineData("[tests, ../other]")]
    [InlineData("/abs")]
    [InlineData("{ a: b }")]
    public void ConfineTo_RejectsAnythingElse(string confineTo) =>
        Assert.Contains("confine_to must be", Assert.Throws<InvalidFlowException>(() => LoadConfined(confineTo)).Message);
}
