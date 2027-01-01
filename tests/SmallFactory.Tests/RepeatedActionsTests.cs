using System.Text.Json;

namespace SmallFactory.Tests;

/// <summary>Repeated Actions in main steps, the id/policy rules that keep routing unambiguous, and the legacy v4 files.</summary>
public class RepeatedActionsTests
{
    private static string PolicyPath(TestEnv env) => Path.Combine(env.FlowDir, "policy.json");

    private static string LoadMessage(TestEnv env) =>
        Assert.Throws<InvalidFlowException>(() => FlowLoader.Load(env.FlowFile)).Message;

    private static TestEnv WithFlow(string yaml, string policy = "[]")
    {
        var env = new TestEnv();
        File.WriteAllText(PolicyPath(env), policy);
        env.WriteFlow(yaml);
        return env;
    }

    // ---- 1/2. repeats in main steps ----

    [Fact]
    public void RepeatedActions_InMainSteps_Load()
    {
        using var env = new TestEnv();
        env.WriteFlow("name: x\nsteps:\n  - action: /write-tests\n  - action: Commit\n  - action: /pass-tests\n  - action: Commit\n");
        Assert.Equal(["/write-tests", "Commit", "/pass-tests", "Commit"], FlowLoader.Load(env.FlowFile).Steps.Select(s => s.Action));

        env.WriteFlow("name: x\nsteps:\n  - action: /write-tests\n  - action: /write-tests\n");
        Assert.Equal(["/write-tests", "/write-tests"], FlowLoader.Load(env.FlowFile).Steps.Select(s => s.Action));
    }

    [Fact]
    public void StepIds_StayUniqueAcrossMainAndRecovery()
    {
        using var env = WithFlow("name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n    id: a\nrecovery:\n  p:\n    max_attempts: 1\n    steps:\n      - action: /verify\n        id: a\n    return_to: a\n");
        Assert.Contains("duplicate id 'a'", LoadMessage(env));
    }

    // ---- 3. once-only actions ----

    [Theory]
    [InlineData("MoveToWorktree,MoveToWorktree", "invalid flow: step 2 (MoveToWorktree): MoveToWorktree may appear only once")]
    [InlineData("MoveToWorktree,MergeToMain,MergeToMain", "invalid flow: step 3 (MergeToMain): MergeToMain may appear only once")]
    [InlineData("MoveToWorktree,MergeToMain,CleanUpWorktree,CleanUpWorktree", "invalid flow: step 4 (CleanUpWorktree): CleanUpWorktree may appear only once")]
    public void OnceOnlyActions_SecondOccurrenceFails(string steps, string expected)
    {
        using var env = new TestEnv();
        env.WriteFlow("name: x\nsteps:\n" + string.Concat(steps.Split(',').Select(a => $"  - action: {a}\n")));
        Assert.Equal(expected, LoadMessage(env));
    }

    // ---- 4. routed-twice id requirement ----

    /// <summary>Main /pass-tests (id implement, routed) plus a retry-implementation recovery path whose /pass-tests carries <paramref name="stepProps"/>.</summary>
    private static string Routed(string stepProps) =>
        "name: x\npolicy: policy.json\nsteps:\n  - action: /pass-tests\n    id: implement\n    route_on: [fail]\n  - action: /verify\n" +
        "recovery:\n  retry-implementation:\n    max_attempts: 1\n    steps:\n      - action: /pass-tests\n" + stepProps +
        "    return_to: implement\n";

    private const string RetryNoId = "        route_on: [fail]\n";
    private const string RetryWithId = "        id: retry\n        route_on: [fail]\n";

    [Fact]
    public void RoutedTwice_RecoveryStepWithoutId_Fails()
    {
        using var env = WithFlow(Routed(RetryNoId));
        Assert.Equal("invalid flow: recovery path 'retry-implementation', step 1 (/pass-tests): id is required because /pass-tests is routed by more than one step", LoadMessage(env));
    }

    [Fact]
    public void RoutedTwice_MainStepWithoutId_Fails()
    {
        using var env = WithFlow("name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n  - action: /pass-tests\n    id: implement\n    route_on: [fail]\n  - action: /pass-tests\n    route_on: [fail]\n");
        Assert.Equal("invalid flow: step 3 (/pass-tests): id is required because /pass-tests is routed by more than one step", LoadMessage(env));
    }

    [Fact]
    public void RoutedTwice_BothWithIds_Loads()
    {
        using var env = WithFlow(Routed(RetryWithId));
        Assert.NotNull(FlowLoader.Load(env.FlowFile));
    }

    [Fact]
    public void RoutedOnce_UnroutedRecoveryStepWithoutId_Loads()
    {
        using var env = WithFlow(Routed(""));
        Assert.NotNull(FlowLoader.Load(env.FlowFile));
    }

    // ---- 5. policy parse ----

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"a":1}""")]
    public void PolicyThatIsNotAWorkflowArray_Fails(string contents)
    {
        using var env = WithFlow("name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n", contents);
        var prefix = $"invalid flow: policy {Path.GetFullPath(PolicyPath(env))}: ";
        var m = LoadMessage(env);
        Assert.StartsWith(prefix, m);
        Assert.True(m.Length > prefix.Length, m);
    }

    // ---- 6. policy rules vs. routed actions ----

    private static string PolicyWith(string expr) => JsonSerializer.Serialize(new[]
    {
        new { WorkflowName = "recovery", Rules = new[] { new { RuleName = "r", SuccessEvent = "retry-implementation", Expression = expr } } },
    });

    public static TheoryData<string> RejectedExpressions => new()
    {
        "action == \"/pass-tests\" && outcome == \"fail\"",
        "action==\"/pass-tests\" && outcome == \"fail\"",
        "action  ==  \"/pass-tests\" && outcome == \"fail\"",
        "action == \"/pass-tests\" && outcome_id == \"x\"",
        "action == \"/pass-tests\" && xid == \"x\"",
        "action == \"/pass-tests\" && my2id == \"x\"",
    };

    public static TheoryData<string> AcceptedExpressions => new()
    {
        "action == \"/pass-tests\" && id == \"implement\" && outcome == \"fail\"",
        "action == \"/pass-tests\" && id==\"implement\"",
        "action == \"/pass-tests\" && (id == \"implement\" || id == \"retry\") && outcome == \"fail\"",
        "action == \"/verify\" && outcome == \"fail\"",
    };

    [Theory]
    [MemberData(nameof(RejectedExpressions))]
    public void RuleNamingRoutedTwiceActionWithoutId_Fails(string expr)
    {
        using var env = WithFlow(Routed(RetryWithId), PolicyWith(expr));
        Assert.Equal("invalid flow: policy rule 'r' names action '/pass-tests', which more than one routed step uses; it must also match on id", LoadMessage(env));
    }

    [Theory]
    [MemberData(nameof(AcceptedExpressions))]
    public void RuleMatchingOnIdOrOtherAction_Loads(string expr)
    {
        using var env = WithFlow(Routed(RetryWithId), PolicyWith(expr));
        Assert.NotNull(FlowLoader.Load(env.FlowFile));
    }

    private static string NestedPolicy(string childExpr) =>
        "[{\"WorkflowName\":\"recovery\",\"Rules\":[{\"RuleName\":\"parent\",\"SuccessEvent\":\"retry-implementation\",\"Operator\":\"Or\",\"Rules\":[{\"RuleName\":\"child\",\"Expression\":" + JsonSerializer.Serialize(childExpr) + "}]}]}]";

    [Fact]
    public void NestedRuleNamingRoutedTwiceActionWithoutId_Fails()
    {
        using var env = WithFlow(Routed(RetryWithId), NestedPolicy("action == \"/pass-tests\" && outcome == \"fail\""));
        Assert.Equal("invalid flow: policy rule 'child' names action '/pass-tests', which more than one routed step uses; it must also match on id", LoadMessage(env));
    }

    [Fact]
    public void NestedRuleMatchingOnId_Loads()
    {
        using var env = WithFlow(Routed(RetryWithId), NestedPolicy("action == \"/pass-tests\" && id == \"implement\" && outcome == \"fail\""));
        Assert.NotNull(FlowLoader.Load(env.FlowFile));
    }

    [Fact]
    public void RuleNamingActionRoutedOnce_NeedsNoId()
    {
        using var env = WithFlow("name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n  - action: /verify\n    id: v\n    route_on: [fail]\n",
            PolicyWith("action == \"/verify\" && outcome == \"fail\""));
        Assert.NotNull(FlowLoader.Load(env.FlowFile));
    }

    // ---- 7. CLI ----

    [Fact]
    public async Task RuleCheckFailure_ExitsThreeBeforeAnyRun()
    {
        using var env = WithFlow(Routed(RetryWithId), PolicyWith("action == \"/pass-tests\" && outcome == \"fail\""));
        var (code, stdout, stderr) = await env.RunAsync();
        Assert.Equal(3, code);
        Assert.Contains("must also match on id", stderr);
        Assert.Equal("", stdout);
        Assert.False(Directory.Exists(env.RunsDir));
    }

    // ---- 8. shipped files ----

    private static string Flows => Path.Combine(TestEnv.RepoRoot, "flows");

    [Fact]
    public void ShippedV4_RetryImplementationStep_HasId()
    {
        var step = FlowLoader.Load(Path.Combine(CodeChangeV4Tests.Legacy, "code-change-v4.yaml")).Recovery!["retry-implementation"].Steps[0];
        Assert.Equal("/pass-tests-v2", step.Action);
        Assert.Equal("retry-implement", step.Id);
    }

    [Fact]
    public void ShippedV4Policy_MatchesImplementationSuspectsTestOnBothIds_OtherRulesUnchanged()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Flows, "code-change-v4.policy.json")));
        var rules = doc.RootElement[0].GetProperty("Rules").EnumerateArray()
            .Select(r => (r.GetProperty("RuleName").GetString(), r.GetProperty("SuccessEvent").GetString(), r.GetProperty("Expression").GetString())).ToList();
        Assert.Equal(
        [
            ("implementation-suspects-test", "diagnose", "action == \"/pass-tests-v2\" && (id == \"implement\" || id == \"retry-implement\") && outcome == \"fail\" && reason == \"suspected_test_defect\""),
            ("tests-failed", "diagnose", "action == \"CheckTests\" && outcome == \"fail\" && reason == \"test_command_failed\""),
            ("verify-found-test-defect", "diagnose", "action == \"/verify-v2\" && outcome == \"fail\" && reason == \"test_defect\""),
            ("verify-found-implementation-defect", "retry-implementation", "action == \"/verify-v2\" && outcome == \"fail\" && reason == \"implementation_defect\""),
            ("diagnosed-test-defect", "repair-tests", "action == \"/diagnose-test-failure\" && outcome == \"pass\" && reason == \"test_defect\""),
            ("diagnosed-implementation-defect", "retry-implementation", "action == \"/diagnose-test-failure\" && outcome == \"pass\" && reason == \"implementation_defect\""),
            ("tests-do-not-compile", "rewrite-tests", "action == \"CheckCommand\" && id == \"tests-compile\" && outcome == \"fail\" && reason == \"command_failed\""),
        ], rules);
    }

    public static TheoryData<string> ShippedFlows
    {
        get
        {
            var d = new TheoryData<string>();
            foreach (var f in Directory.GetFiles(Path.Combine(TestEnv.RepoRoot, "flows"), "*.yaml").Order()) d.Add(Path.GetFileName(f));
            return d;
        }
    }

    [Theory]
    [MemberData(nameof(ShippedFlows))]
    public void EveryShippedFlow_Loads(string file)
    {
        var path = Path.Combine(Flows, file);
        Assert.NotNull(FactoryFileLoader.IsFactoryFlow(path) ? new FactoryFileLoader().Load(path) : (object)FlowLoader.Load(path));
    }

    // ---- 9. a Run with two Commits ----

    [Fact]
    public async Task RunWithTwoCommits_RunsBoth_EachItsOwnJob()
    {
        using var g = new GitRunEnv();
        g.Flow("/write-tests", "Commit", "/pass-tests", "Commit");
        var before = int.Parse(GitEnv.Git(g.Ws, "rev-list", "--count", g.InitialHead).Trim());

        var (code, stdout, stderr) = await g.Env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        var jobs = g.Env.Jobs();
        Assert.Equal(["1-write-tests", "2-commit", "3-pass-tests", "4-commit"], jobs.Select(j => (string)j["id"]));
        Assert.All(jobs, j => { Assert.Equal("completed", j["status"]); Assert.Equal("pass", j["outcome"]); });
        Assert.True(Directory.Exists(Path.Combine(g.Env.RunDir, "jobs", "2-commit")));
        Assert.True(Directory.Exists(Path.Combine(g.Env.RunDir, "jobs", "4-commit")));
        Assert.Equal(before + 2, int.Parse(GitEnv.Git(g.Ws, "rev-list", "--count", "HEAD").Trim()));
    }

    // ---- 10. docs ----

    [Fact]
    public void CliDoc_DescribesRepeatedActionRules()
    {
        var doc = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "docs", "cli.md"));
        Assert.DoesNotContain("Unique within the Flow", doc);
        Assert.Contains("may appear only once", doc);
        Assert.Contains("routed by more than one step", doc);
        Assert.Contains("must also match on id", doc);
    }
}
