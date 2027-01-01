using System.Text.RegularExpressions;

namespace SmallFactory.Tests;

/// <summary>The recovery paths of the shipped <c>code-change-v4</c> Flow, end to end.</summary>
public partial class CodeChangeV4Tests
{
    private const string RedCommitted = "MoveToWorktree WriteTests BuildTests Commit";
    private const string Implement = "PassTests CheckTests Verify";
    private const string Repaired = "DiagnoseTestFailure RepairTests CheckRed";

    private static void AssertRecovered(V4Run r, string trace)
    {
        Assert.True(r.Code == 0, r.Text);
        Assert.Equal("paused", r.Status);
        Assert.Equal(trace.Split(' '), r.Actions);
        var paused = r.G.Env.Journal().Last(j => FactoryEnv.Event(j) == "attempt.paused");
        Assert.Equal("ApproveIfRecovered", paused.GetProperty("action").GetString());
        Assert.Equal("approval-required", paused.GetProperty("outcome").GetString());
        Assert.Equal(r.Before, r.RemoteMain);
    }

    [Fact]
    public async Task BuildFailure_RewritesAndRebuildsTheTests_ThenCommitsThemRed()
    {
        using var r = new V4Run();

        await r.RunAsync(buildFailures: 1);

        AssertRecovered(r, $"MoveToWorktree WriteTests BuildTests WriteTests BuildTests Commit {Implement} Commit");
        Assert.Contains("(red-tests)", GitEnv.Git(r.Worktree, "log", "--format=%s", $"{r.Before}..HEAD"));
    }

    [Theory]
    [InlineData("PassTests", "test-defect", $"{RedCommitted} PassTests {Repaired} {Implement} Commit")]
    [InlineData("PassTests", "implementation-defect", $"{RedCommitted} PassTests DiagnoseTestFailure {Implement} Commit")]
    [InlineData("CheckTests", "test-defect", $"{RedCommitted} PassTests CheckTests {Repaired} {Implement} Commit")]
    [InlineData("CheckTests", "implementation-defect", $"{RedCommitted} PassTests CheckTests DiagnoseTestFailure {Implement} Commit")]
    [InlineData("Verify", "test-defect", $"{RedCommitted} {Implement} {Repaired} {Implement} Commit")]
    [InlineData("Verify", "implementation-defect", $"{RedCommitted} {Implement} DiagnoseTestFailure {Implement} Commit")]
    public async Task ASuspectedTestDefect_IsDiagnosed_AndRepairedOrReimplemented(string from, string verdict, string trace)
    {
        using var r = new V4Run();

        await r.RunAsync(
            passTests: from == "PassTests" ? "suspected-test-defect,pass" : "pass",
            testFailures: from == "CheckTests" ? 1 : 0,
            verify: from == "Verify" ? "test-defect,pass" : "pass",
            diagnose: verdict);

        AssertRecovered(r, trace);
        if (verdict == "test-defect")
            Assert.Contains("red-confirmed", r.Ended.Select(j => j.GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task VerifyImplementationDefect_RetriesTheImplementation()
    {
        using var r = new V4Run();

        await r.RunAsync(verify: "implementation-defect,pass");

        AssertRecovered(r, $"{RedCommitted} {Implement} {Implement} Commit");
    }

    [Fact]
    public async Task RepairTests_PausesForAQuestion_AndResumesTheSameAttempt()
    {
        using var r = new V4Run();

        await r.RunAsync(verify: "test-defect,pass", diagnose: "test-defect", repair: "blocked,pass");

        Assert.Equal("paused", r.Status);
        Assert.Equal($"{RedCommitted} {Implement} DiagnoseTestFailure".Split(' '), r.Actions);
        var asked = r.G.Env.Journal().Last(j => FactoryEnv.Event(j) == "attempt.paused");
        Assert.Equal("RepairTests", asked.GetProperty("action").GetString());
        var editable = Regex.Match(r.Text, @"Answer the questions in (\S+)").Groups[1].Value;
        string[] resume = ["resume", r.Id, "--runs-dir", Path.GetDirectoryName(r.RunDir)!];

        var (refused, _, _) = await r.G.Env.RunAsync(resume);

        Assert.Equal(1, refused);
        Assert.Equal("paused", r.Status);
        Assert.Equal($"{RedCommitted} {Implement} DiagnoseTestFailure".Split(' '), r.Actions);

        File.WriteAllText(editable, PauseEnv.Questions(PauseEnv.Answer));
        var (code, output, err) = await r.G.Env.RunAsync(resume);
        (r.Code, r.Text) = (code, output + err);

        AssertRecovered(r, $"{RedCommitted} {Implement} {Repaired} {Implement} Commit");
        var resumed = Assert.Single(r.G.Env.Journal(), j => FactoryEnv.Event(j) == "attempt.resumed");
        Assert.Equal("RepairTests", resumed.GetProperty("action").GetString());
        Assert.Equal(1, resumed.GetProperty("attempt").GetInt32());
        var prompt = File.ReadAllText(r.Log("repair-prompt.log"));
        Assert.Contains(PauseEnv.HandoffText, prompt);
        Assert.Contains("ANSWER-Postgres-8d", prompt);
    }

    [Fact]
    public async Task ARepairedTestThatPassesAgainstTheBaseline_HaltsAtCheckRed()
    {
        using var r = new V4Run();

        await r.RunAsync(verify: "test-defect,pass", diagnose: "test-defect", repaired: "WEAK");

        Assert.True(r.Code == 1, r.Text);
        Assert.Equal($"{RedCommitted} {Implement} {Repaired}".Split(' '), r.Actions);
        Assert.Equal("red-not-confirmed", r.Last("outcome"));
        AssertAliveAndUnpublished(r);
    }

    [Theory]
    [InlineData("DiagnoseTestFailure", "ambiguous-intent")]
    [InlineData("DiagnoseTestFailure", "inconclusive")]
    [InlineData("DiagnoseTestFailure", "baseline-test-defect")]
    [InlineData("RepairTests", "fail")]
    [InlineData("WriteTests", "fail")]
    [InlineData("PassTests", "fail")]
    public async Task AFailureInsideARecovery_HaltsBeforePublication(string action, string outcome)
    {
        using var r = new V4Run();

        await r.RunAsync(
            buildFailures: action == "WriteTests" ? 1 : 0,
            writeTests: action == "WriteTests" ? "pass,fail" : "pass",
            passTests: action == "PassTests" ? "pass,fail" : "pass",
            verify: action == "PassTests" ? "implementation-defect,pass" : action == "WriteTests" ? "pass" : "test-defect,pass",
            diagnose: action == "DiagnoseTestFailure" ? outcome : "test-defect",
            repair: action == "RepairTests" ? outcome : "pass");

        Assert.True(r.Code == 1, r.Text);
        Assert.Equal(action, r.Last("action"));
        Assert.Equal(outcome, r.Last("outcome"));
        AssertAliveAndUnpublished(r);
    }

    [Theory]
    [InlineData("build")]
    [InlineData("suspected")]
    [InlineData("tests")]
    [InlineData("verify-test")]
    [InlineData("verify-implementation")]
    public async Task ARecoveryThatKeepsFailing_ExhaustsItsBound_AndHalts(string what)
    {
        using var r = new V4Run();

        await r.RunAsync(
            buildFailures: what == "build" ? 99 : 0,
            passTests: what == "suspected" ? "suspected-test-defect" : "pass",
            testFailures: what == "tests" ? 99 : 0,
            verify: what switch { "verify-test" => "test-defect", "verify-implementation" => "implementation-defect", _ => "pass" },
            diagnose: what == "tests" ? "implementation-defect" : "test-defect");

        // 1, not the 2 of the harness's launch cap
        Assert.True(r.Code == 1, r.Text);
        AssertAliveAndUnpublished(r);
    }

    [Fact]
    public async Task Diagnosis_ThatChangesTheWorkspace_FailsTheAttempt()
    {
        using var r = new V4Run();

        await r.RunAsync(verify: "test-defect", diagnose: "test-defect", diagnoseShell: "echo meddled > src/impl.txt");

        Assert.True(r.Code == 2, r.Text);
        Assert.Equal($"{RedCommitted} {Implement} DiagnoseTestFailure".Split(' '), r.Actions);
        Assert.Equal("failed", r.Last("state"));
        AssertAliveAndUnpublished(r);
    }
}
